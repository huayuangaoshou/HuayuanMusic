using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace KugouAvaloniaPlayer.Services;

// One instance per folder transaction. Never equate independent copies by title or content.
internal sealed class LocalFileRelocation
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);

    private static string? Identity(string path)
    {
        if (!OperatingSystem.IsWindows() || path.StartsWith(@"\\",StringComparison.Ordinal)) return null;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(handle, out var i) || i.Volume == 0 || i.Links != 1 ||
                (i.IndexHigh | i.IndexLow) == 0 || (i.Attributes & (uint)FileAttributes.Directory) != 0)
                return null;
            // Windows can preserve a destination name's old creation time across a rename.
            // Use the same file handle for the physical ID and bounded content samples.
            long size = ((long)i.SizeHigh << 32) | i.SizeLow;
            if (size <= 0 || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            Span<byte> sample = stackalloc byte[(int)Math.Min(size, 8192)];
            int head = Math.Min(sample.Length, 4096);
            if (RandomAccess.Read(handle, sample[..head], 0) != head) return null;
            int tail = sample.Length - head;
            if (tail > 0 && RandomAccess.Read(handle, sample[head..], size-tail) != tail) return null;
            return $"{i.Volume:X8}-{i.IndexHigh:X8}{i.IndexLow:X8}-{size:X16}-" +
                   $"{i.Written.dwHighDateTime:X8}{i.Written.dwLowDateTime:X8}-{Convert.ToHexString(SHA256.HashData(sample))}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private readonly SqliteConnection db;
    private readonly SqliteTransaction tx;
    private readonly Dictionary<string,(long Id,string Path)> moves = new(StringComparer.OrdinalIgnoreCase);

    internal LocalFileRelocation(SqliteConnection connection, SqliteTransaction transaction)
    {
        db = connection;
        tx = transaction;
        using var create = Command("""
            CREATE TABLE IF NOT EXISTS local_file_identity(
                track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
                identity_key TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_local_identity_key ON local_file_identity(identity_key);
            """);
        create.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql)
    {
        var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = sql;
        return query;
    }

    internal string? Observe(string path)
    {
        var key = Identity(path);
        if (key == null) return null;
        using var find = Command("""
            SELECT t.id,t.local_path FROM local_file_identity f JOIN tracks t ON f.track_id=t.id
            WHERE f.identity_key=$key AND t.source_type='LocalFile' AND COALESCE(t.remote_url,'')='' LIMIT 2
            """);
        find.Parameters.AddWithValue("$key",key);
        long id;
        string old;
        using (var rows=find.ExecuteReader())
        {
            if (!rows.Read()) return key;
            id=rows.GetInt64(0);
            old=rows.GetString(1);
            if (rows.Read() || old==path || !Path.IsPathFullyQualified(old) ||
                old.StartsWith(@"\\",StringComparison.Ordinal)) return key;
        }
        if (!old.Equals(path,StringComparison.OrdinalIgnoreCase))
        {
            try { File.GetAttributes(old); return key; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return key; }
        }
        if (Identity(path)!=key) throw new IOException("扫描时文件发生变化，请重新扫描");
        using var move = Command("""
            UPDATE tracks SET local_path=$new WHERE id=$id AND local_path=$old
            AND NOT EXISTS(SELECT 1 FROM tracks WHERE id<>$id AND local_path=$new COLLATE NOCASE)
            """);
        move.Parameters.AddWithValue("$id",id);
        move.Parameters.AddWithValue("$new",path);
        move.Parameters.AddWithValue("$old",old);
        if (move.ExecuteNonQuery()==1) moves.Add(old,(id,path));
        return key;
    }

    internal void Remember(long id,string? key)
    {
        using var save = Command(key==null ? "DELETE FROM local_file_identity WHERE track_id=$id" : """
            INSERT INTO local_file_identity(track_id,identity_key) VALUES($id,$key)
            ON CONFLICT(track_id) DO UPDATE SET identity_key=excluded.identity_key
            WHERE identity_key<>excluded.identity_key
            """);
        save.Parameters.AddWithValue("$id",id);
        if (key!=null) save.Parameters.AddWithValue("$key",key);
        save.ExecuteNonQuery();
    }

    internal void UpdateRecords()
    {
        if (moves.Count==0) return;
        foreach (var (scope,key) in new[]{(LocalMusicRecordStore.Scope,"favorites"),
            (LocalMusicRecordStore.Scope,"history"),("playback_queue","app")})
        {
            using var read = Command("SELECT value FROM kv_store WHERE scope=$scope AND key=$key");
            read.Parameters.AddWithValue("$scope",scope);
            read.Parameters.AddWithValue("$key",key);
            if (read.ExecuteScalar() is not string text || string.IsNullOrWhiteSpace(text)) continue;
            var model = JsonNode.Parse(text)?.AsObject() ?? throw new InvalidDataException("本地记录格式异常");
            var changed=false;
            foreach (var name in key=="app" ? new[]{"Items","OriginalItems"} : new[]{"Items"})
            {
                if (model[name] is not JsonArray list) continue;
                foreach (var item in list)
                {
                    if (item?["LocalFilePath"]?.GetValue<string>() is not string from ||
                        !moves.TryGetValue(from,out var move) || item["LocalSourceType"]?.GetValue<string>()!="LocalFile" ||
                        (key=="app" && item["LocalTrackId"]?.GetValue<long>()!=move.Id)) continue;
                    item["LocalFilePath"]=move.Path;
                    changed=true;
                }
            }
            if (!changed) continue;
            using var write = Command("UPDATE kv_store SET value=$json,updated_at=$now WHERE scope=$scope AND key=$key");
            write.Parameters.AddWithValue("$json",model.ToJsonString());
            write.Parameters.AddWithValue("$now",AppDatabase.FormatDateTime(DateTime.UtcNow));
            write.Parameters.AddWithValue("$scope",scope);
            write.Parameters.AddWithValue("$key",key);
            write.ExecuteNonQuery();
        }
    }
}
