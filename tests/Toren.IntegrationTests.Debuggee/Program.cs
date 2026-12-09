// Debuggee for the Toren integration tests.
// Tests locate lines by their "BREAKPOINT:<name>" marker, so this file can be edited
// without updating hard-coded line numbers in the tests.
using System.Diagnostics;

// A second, named thread so tests can check that every thread is listed and inspectable.
var worker = new Thread(static () =>
{
    while (true)
    {
        Thread.Sleep(20); // BREAKPOINT:worker
    }
})
{
    IsBackground = true,
    Name = "Toren worker",
};
worker.Start();

// Two threads running the very same line, for hit counts shared across threads.
for (var index = 1; index <= 2; index++)
{
    new Thread(static () =>
    {
        while (true)
        {
            SharedWork.Run();
        }
    })
    {
        IsBackground = true,
        Name = $"Toren shared {index}",
    }.Start();
}

Console.WriteLine($"READY {Environment.ProcessId}");
Console.Out.Flush();

var counter = 0;
var lifetime = Stopwatch.StartNew();

// Nested objects and a large collection, for testing the expandable Locals/Watch tree.
var order = new Order("A-17", new Customer("Ana", new Address("Sarajevo")), Enumerable.Range(1, 250).ToList());

// Safety net: the process ends by itself if a test run forgets to stop it.
while (lifetime.Elapsed < TimeSpan.FromMinutes(5))
{
    counter++;
    var label = $"tick {counter}"; // BREAKPOINT:loop
    Thread.Sleep(50);
    GC.KeepAlive(label);
    GC.KeepAlive(order);
}

internal static class SharedWork
{
    private static int s_calls;

    public static int Calls => Volatile.Read(ref s_calls);

    public static void Run()
    {
        Interlocked.Increment(ref s_calls); // BREAKPOINT:shared
        Thread.Sleep(10);
    }
}

internal sealed record Address(string City);

internal sealed record Customer(string Name, Address Address);

internal sealed record Order(string Id, Customer Customer, List<int> Items);
