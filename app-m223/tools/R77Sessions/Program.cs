using HuayuanMusic.Provider.Kugou;
using System.Reflection;

var a = new FixtureKgTransport();
var b = new FixtureKgTransport();
using var provider = new KugouProvider(alias => new FixtureSdkGateway(alias=="demo-a" ? a : b));
provider.Enable();
await provider.LoginFixtureAsync("demo-a");
var serial = (SemaphoreSlim)typeof(KugouProvider).GetField("serial", BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(provider)!;
int passed = 0;
void Check(bool value, string label)
{
    if (!value) throw new Exception(label);
    Console.WriteLine($"PASS {++passed} {label}");
}
Check((await provider.SearchAsync("测试")).Tracks.Count==2 && a.Calls==1,"initial fixture search");
// Place an account switch before a read waiting for the same serial SDK slot.
await serial.WaitAsync();
var replace = provider.LoginFixtureAsync("demo-b");
var old = provider.SearchAsync("测试");
serial.Release();
await replace;
try { await old; throw new Exception("old search dispatched"); }
catch (UnauthorizedAccessException) { Check(a.Calls==1 && b.Calls==0,"queued read rejected before transport"); }
Check((await provider.SearchAsync("测试")).Tracks.Count==2 && b.Calls==1,"new account search");
using var cancel=new CancellationTokenSource();
await serial.WaitAsync();
var pending=provider.SearchAsync("测试",ct:cancel.Token);
cancel.Cancel();
serial.Release();
try { await pending; throw new Exception("cancelled request dispatched"); }
catch(OperationCanceledException) { Check(b.Calls==1,"cancelled request not sent"); }
await provider.LogoutAsync();
try { await provider.SearchAsync("测试"); throw new Exception("signed out request dispatched"); }
catch (UnauthorizedAccessException) { Check(b.Calls==1 && a.ClaimCalls==0 && b.ClaimCalls==0,"logout blocked search, zero claims"); }
