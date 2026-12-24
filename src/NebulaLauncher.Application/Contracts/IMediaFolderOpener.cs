namespace NebulaLauncher.Application.Contracts;

public interface IMediaFolderOpener
{
    string NormalizeDirectory(string path, bool requireExists = true);
    void Open(string path);
}
