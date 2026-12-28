namespace AmneziaGeo.Server.Api.Updates;

internal sealed class TestUpdateChannel
{
    private readonly string _file;

    public TestUpdateChannel(string directory)
    {
        _file = Path.Combine(directory, "test-channel");
    }

    public string? Read()
    {
        try
        {
            return File.ReadAllText(_file).Trim() switch
            {
                UpdateOptions.Test => UpdateOptions.Test,
                UpdateOptions.Beta => UpdateOptions.Beta,
                _ => UpdateOptions.Stable,
            };
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public void Enable()
    {
        if (Read() is null)
        {
            Write(UpdateOptions.Test, replace: false);
        }
    }

    public void Select(string channel) => Write(channel, replace: true);

    private void Write(string channel, bool replace)
    {
        var folder = Path.GetDirectoryName(_file)!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, ".test-channel-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temporary, channel + "\n");
            File.Move(temporary, _file, overwrite: replace);
        }
        catch (IOException) when (!replace && File.Exists(_file))
        {
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
