namespace AmneziaGeo.Server.Routing.Host;

/// <summary>
/// Whether the VPN interfaces should run and whether the last change reached that state.
/// </summary>
public sealed record EndpointRuntimeStatus(bool Running, bool Settled);

/// <summary>
/// Keeps the operating state of the VPN interfaces.
/// </summary>
public sealed class EndpointRuntime
{
    private readonly string? _marker;

    private volatile EndpointRuntimeStatus _status;

    /// <summary>
    /// ctor
    /// </summary>
    public EndpointRuntime(string? marker = null)
    {
        _marker = marker;
        _status = new EndpointRuntimeStatus(!Stopped(marker), true);
    }

    public EndpointRuntimeStatus Status => _status;

    public bool Running => _status.Running;

    /// <summary>
    /// Records the requested state before changing the host.
    /// </summary>
    public void Begin(bool running)
    {
        if (_marker is not null && running != Running)
        {
            if (running)
            {
                File.Delete(_marker);
            }
            else
            {
                using var marker = File.Open(_marker, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
        }

        _status = new EndpointRuntimeStatus(running, false);
    }

    public void Complete(bool settled) => _status = Status with { Settled = settled };

    private static bool Stopped(string? marker)
    {
        if (marker is null)
        {
            return false;
        }

        try
        {
            File.GetAttributes(marker);

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
}
