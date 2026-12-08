// Debuggee for the Toren integration tests.
// Tests locate lines by their "BREAKPOINT:<name>" marker, so this file can be edited
// without updating hard-coded line numbers in the tests.
using System.Diagnostics;

Console.WriteLine($"READY {Environment.ProcessId}");
Console.Out.Flush();

var counter = 0;
var lifetime = Stopwatch.StartNew();

// Safety net: the process ends by itself if a test run forgets to stop it.
while (lifetime.Elapsed < TimeSpan.FromMinutes(5))
{
    counter++;
    var label = $"tick {counter}"; // BREAKPOINT:loop
    Thread.Sleep(50);
    GC.KeepAlive(label);
}
