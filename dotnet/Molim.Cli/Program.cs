using System.Text;
using Molim.Cli;
using Molim.Core.Lookup;

// The cache of lookups and the logs are MoLiM's own files, never in a library.
var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoLiM");

// Titles in any script must stay whole. The code page of the console would turn "ž" into "z" without a word, also in a file.
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
var before = Console.OutputEncoding;
if (!Console.IsOutputRedirected)
    Console.OutputEncoding = utf8;

using var stop = new CancellationTokenSource();
// An import can be stopped at once: the database then stays as it was. Processing ends the current folder first.
if (args is ["movies" or "series" or "fix-prefixes" or "find-ids" or "refresh", ..])
{
    Console.CancelKeyPress += (_, e) =>
    {
        // Only the first time, so that a second Ctrl+C always works.
        e.Cancel = !stop.IsCancellationRequested;
        stop.Cancel();
    };
}

using var redirected = Console.IsOutputRedirected ? new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true } : null;
try
{
    using var lookups = new Lookups(() => ApiKeys.Load(Path.Combine(Environment.CurrentDirectory, ".env")), Path.Combine(data, "cache"));
    return await new Application(redirected ?? Console.Out, Console.Error, lookups, Path.Combine(data, "logs")).RunAsync(args, stop.Token);
}
finally
{
    if (!Console.IsOutputRedirected)
        Console.OutputEncoding = before;
}
