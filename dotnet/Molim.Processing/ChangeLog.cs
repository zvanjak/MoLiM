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
/// {"id":4,"failed":"..."}
/// {"id":3,"undone":true}
/// {"id":5,"time":"...","action":"rename","from":"D:\\Films\\__Heat  (1995) ...","to":"D:\\Films\\Heat.1995","undoes":4}
/// </code>
/// A line is on the disk before its change starts, so that no change can be missing. To undo, go from the last
/// line to the first, without the ids that failed or that the run itself has undone: move and rename back, and
/// delete the file of each "write" and the empty folder of each "create". <see cref="ChangeUndoer"/> does that, and
/// adds lines with "undoes", the id of what they put back; its actions "delete" and "remove" are for a file and for
/// an empty folder. Older logs have no "sha256", the hash of the file as it was written.
/// </summary>
internal sealed class ChangeLog : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly FileStream _file;
    private readonly TimeProvider _time;
    private int _id;

    /// <summary>Opens an existing log to add to it. Nobody else can write to it meanwhile.</summary>
    /// <exception cref="ProcessingException">It cannot be opened.</exception>
    public static ChangeLog Reopen(string path, TimeProvider time)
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
                return new ChangeLog(file, time, last);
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

    public static string HashOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public int Move(string from, string to, Action change) => Run(id => new { id, time = Now(), action = "move", from, to }, change);

    public int Rename(string from, string to, Action change) => Run(id => new { id, time = Now(), action = "rename", from, to }, change);

    // The same for putting back a change of an earlier run.
    public int MoveBack(int undoes, string action, string from, string to, Action change) => Run(id => new { id, time = Now(), action, from, to, undoes }, change);

    public int TakeBack(int undoes, string action, string path, Action change) => Run(id => new { id, time = Now(), action, path, undoes }, change);

    /// <summary>Puts back a change of this run.</summary>
    public void Undo(int id, Action undo)
    {
        undo();
        Append(new { id, undone = true });
    }

    private int Run(Func<int, object> describe, Action change)
    {
        var id = ++_id;
        Append(describe(id));
        try
        {
            change();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Append(new { id, failed = e.Message });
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
