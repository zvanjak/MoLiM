namespace Molim.Core.Tests;

internal static class TestFolder
{
    /// <summary>Deletes a folder; the window's background work may still have a file open for a moment.</summary>
    public static void Delete(string path)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 50)
            {
                Thread.Sleep(20);
            }
        }
    }
}
