using Molim.Core;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Molim.Processing;

/// <summary>
/// The record of what an apply changed, one JSON object per line:
/// <code>
/// {"id":1,"time":"...","action":"create","path":"D:\\Films\\Heat.1995"}
/// {"id":2,"time":"...","action":"move","from":"D:\\Films\\Heat.1995.mkv","to":"D:\\Films\\Heat.1995\\Heat.1995.mkv"}
/// {"id":3,"time":"...","action":"write","path":"D:\\Films\\Heat.1995\\Film data - Heat (1995).txt","sha256":"..."}
/// {"id":4,"time":"...","action":"rename","from":"D:\\Films\\Heat.1995","to":"D:\\Films\\__Heat  (1995) ..."}
/// {"id":5,"time":"...","action":"replace","from":"...\\old.txt","path":"...\\new.txt","sha256":"...","old":"...","written":"...","backup":"5.txt"}
/// {"id":4,"failed":"..."}
/// {"id":3,"undone":true}
/// {"id":7,"unsure":"..."}
/// {"id":6,"time":"...","action":"rename","from":"D:\\Films\\__Heat  (1995) ...","to":"D:\\Films\\Heat.1995","undoes":4}
/// </code>
/// A line is on the disk before its change starts, so that no change can be missing. To undo, go from the last
/// line to the first, without the ids that failed or that the run itself has undone: move and rename back, and
/// delete the file of each "write" and the empty folder of each "create". <see cref="ChangeUndoer"/> does that, and
/// adds lines with "undoes", the id of what they put back; its actions "delete" and "remove" are for a file and for
/// an empty folder. "replace" gives a text file new content and perhaps another name; "sha256" is of the new content,
/// "old" of the old one, "written" is when the old one was written, and "backup" is its copy in the folder beside the
/// log that has the name of the log with "-old". "restore" puts it back, and "keep" says that an undo left the new one,
/// because somebody changed it. "unsure" says that the drive went away during the change, so that only a look at the disk can
/// tell whether it was made. "share" is the network share of the drive, whose letter can belong to another one later.
/// Older logs have no "sha256", the hash of the file as it was written.
/// </summary>
internal sealed class ChangeLog : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly FileStream _file;
    private readonly TimeProvider _time;
    private int _id;
    private string? _share;

    /// <summary>The library folder of the changes that follow.</summary>
    public required string Root
    {
        get;
        set => (field, _share) = (value, Roots.Share(value));
    }

    /// <summary>Where the old versions of replaced files are, for the log with this path.</summary>
    public static string BackupFolder(string logPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(logPath))!, Path.GetFileNameWithoutExtension(logPath) + "-old");

    /// <summary>Opens an existing log to add to it. Nobody else can write to it meanwhile.</summary>
    /// <exception cref="ProcessingException">It cannot be opened.</exception>
    public static ChangeLog Reopen(string path, string root, TimeProvider time)
    {
        try
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            try
            {
                var content = new byte[file.Length];
                file.ReadExactly(content);
                // Half a line at the end is of a change that never started. More must not be added to it.
                var length = Array.LastIndexOf(content, (byte)'\n') + 1;
                var last = ChangeHistory.LastId(Encoding.UTF8.GetString(content, 0, length));
                file.SetLength(length);
                file.Seek(0, SeekOrigin.End);
                return new ChangeLog(file, time, last) { Root = root };
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The log of the change cannot be opened, so nothing was changed: {e.Message}");
        }
    }

    private ChangeLog(FileStream file, TimeProvider time, int lastId) => (_file, _time, _id) = (file, time, lastId);

    public ChangeLog(string path, TimeProvider time)
    {
        _time = time;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The log of the changes cannot be made, so nothing was changed: {e.Message}");
        }
    }

    public void Dispose() => _file.Dispose();

    /// <summary>Makes a change; the number returned is for <see cref="Undo"/>.</summary>
    public int Create(string path, Action change) => Run(id => new { id, time = Now(), action = "create", path }, change);

    public int WriteFile(string path, byte[] content, Action change) =>
        Run(id => new { id, time = Now(), action = "write", path, sha256 = HashOf(content) }, change);

    /// <summary>First keeps a copy of the old file, and then makes the change.</summary>
    public int Replace(string from, string path, byte[] old, DateTime written, byte[] content, Action change)
    {
        var folder = BackupFolder(_file.Name);
        var backup = string.Create(CultureInfo.InvariantCulture, $"{_id + 1}.txt");
        Directory.CreateDirectory(folder);
        using (var file = new FileStream(Path.Combine(folder, backup), FileMode.Create, FileAccess.Write))
        {
            file.Write(old);
            file.Flush(flushToDisk: true);
        }
        return Run(id => new { id, time = Now(), action = "replace", from, path, sha256 = HashOf(content), old = HashOf(old), written = written.ToString("O", CultureInfo.InvariantCulture), backup }, change);
    }

    public static string HashOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public int Move(string from, string to, Action change) => Run(id => new { id, time = Now(), action = "move", from, to }, change);

    public int Rename(string from, string to, Action change) => Run(id => new { id, time = Now(), action = "rename", from, to }, change);

    // The same for putting back a change of an earlier run.
    public int MoveBack(int undoes, string action, string from, string to, Action change) => Run(id => new { id, time = Now(), action, from, to, undoes }, change);

    public int TakeBack(int undoes, string action, string path, Action change) => Run(id => new { id, time = Now(), action, path, undoes }, change);

    /// <summary>Puts back a change of this run.</summary>
    public void Undo(int id, Action undo)
    {
        try
        {
            undo();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && !Directory.Exists(Root))
        {
            Append(new { id, unsure = e.Message });
            throw;
        }
        Append(new { id, undone = true });
    }

    /// <summary>A look at the disk showed that an unsure change was never made.</summary>
    public void DidNotHappen(int id) => Append(new { id, failed = "The drive went away before it." });

    private int Run(Func<int, object> describe, Action change)
    {
        var id = ++_id;
        var line = JsonSerializer.SerializeToNode(describe(id), Json)!.AsObject();
        if (_share is not null)
            line["share"] = _share;
        Append(line);
        try
        {
            change();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Append(Directory.Exists(Root) ? new { id, failed = e.Message } : (object)new { id, unsure = e.Message });
            throw;
        }
        return id;
    }

    private string Now() => _time.GetLocalNow().ToString("O");

    private void Append(object line)
    {
        try
        {
            _file.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line, Json) + "\n"));
            _file.Flush(flushToDisk: true);
        }
        catch (IOException e)
        {
            throw new ChangeLogException($"The log of the changes cannot be written, so the run was stopped: {e.Message}");
        }
    }
}

/// <summary>The log failed in the middle of a run. What it holds was done; nothing more was started.</summary>
public sealed class ChangeLogException(string message) : Exception(message);
