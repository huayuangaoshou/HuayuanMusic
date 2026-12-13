using KugouAvaloniaPlayer.Services;

namespace HuayuanPreview;

internal static class LocalFolderMaintenance
{
    // Folder membership follows the disk. The shared track and manual entries survive absence.
    internal static async Task<Dictionary<int, bool>> RescanAsync(LocalMusicLibraryService store,
        IEnumerable<string> folders, IEnumerable<(int Id, string Path)> known)
    {
        var scanned = new List<string>();
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            await store.ImportFolderAsync(folder).ConfigureAwait(false);
            scanned.Add(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
        }

        var availability = new Dictionary<int, bool>();
        foreach (var (id, path) in known)
        {
            if (!scanned.Any(folder => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))) continue;
            try { availability[id] = !File.GetAttributes(path).HasFlag(FileAttributes.Directory); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            { availability[id] = false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { /* Unknown availability. Keep the previous state. */ }
        }
        return availability;
    }

    // Only an explicit library removal may cascade into manual playlist entries.
    internal static async Task RemoveExplicitlyAsync(IEnumerable<long> trackIds)
    {
        await using(var db=await AppDatabase.CreateConnectionAsync())
        {
            using var transaction=db.BeginTransaction();
            foreach(var trackId in trackIds.Distinct())
            {
                await using var delete=db.CreateCommand();
                delete.Transaction=transaction;
                delete.CommandText="DELETE FROM tracks WHERE id=$id AND source_type='LocalFile'";
                delete.Parameters.AddWithValue("$id",trackId);
                await delete.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }
    }
}
