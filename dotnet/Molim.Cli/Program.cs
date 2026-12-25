using System.Text;
using Molim.Cli;
using Molim.Core.Lookup;

// The cache of lookups and the logs are MoLiM's own files, never in a library.
var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoLiM");

// Titles in any script must be readable in the console. When the output goes to a file or a pipe, the reader's encoding stays.
var before = Console.OutputEncoding;
if (!Console.IsOutputRedirected)
    Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

using var stop = new CancellationTokenSource();
// An import can be stopped at once: the database then stays as it was. Processing ends the current folder first.
if (args is ["movies" or "series", ..])
{
    Console.CancelKeyPress += (_, e) =>
    {
        // Only the first time, so that a second Ctrl+C always works.
        e.Cancel = !stop.IsCancellationRequested;
        stop.Cancel();
    };
}

try
{
    using var lookups = new Lookups(() => ApiKeys.Load(Path.Combine(Environment.CurrentDirectory, ".env")), Path.Combine(data, "cache"));
    return await new Application(Console.Out, Console.Error, lookups, Path.Combine(data, "logs")).RunAsync(args, stop.Token);
}
finally
{
    if (!Console.IsOutputRedirected)
        Console.OutputEncoding = before;
}
