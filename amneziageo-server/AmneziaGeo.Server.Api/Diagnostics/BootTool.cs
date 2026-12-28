using System.Diagnostics;
using System.Text.Json;
using AmneziaGeo.Server.Api.Updates;

namespace AmneziaGeo.Server.Api.Diagnostics;

internal interface IBootTool
{
    Task<BootStatus> CheckAsync();
    Task<string> RepairAsync(BootStatus status, Action<string> progress);
}

internal sealed class BootTool : IBootTool
{
    private const string Command = "/usr/local/bin/amneziageo-server";

    internal static string? Unavailable(bool linux, string? container, Func<string, bool> exists)
    {
        if (!linux)
        {
            return "unavailable";
        }

        if (UpdateModes.Detect(AppContext.BaseDirectory, exists, container) == UpdateModes.Docker
            || exists("/run/.containerenv"))
        {
            return "container";
        }

        return exists(Command) ? null : "missingTool";
    }

    private static string? Limitation() => Unavailable(OperatingSystem.IsLinux(),
        Environment.GetEnvironmentVariable(UpdateModes.ContainerVariable), File.Exists);

    public async Task<BootStatus> CheckAsync()
    {
        if (Limitation() is { } reason)
        {
            return BootStatus.Unavailable(reason);
        }

        using var process = Start("boot-check");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var json = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? Parse(json) : BootStatus.Unavailable("checkFailed");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }

    internal static BootStatus Parse(string json)
    {
        var status = JsonSerializer.Deserialize<BootStatus>(json, JsonSerializerOptions.Web);
        if (status is not { Current: not null, Next: not null, Target: not null, Reasons: not null, Plan: not null }
            || status.State is not ("ready" or "unknown" or "updating" or "bootRisk" or "vpnRisk" or "unavailable"))
        {
            return BootStatus.Unavailable("checkFailed");
        }

        return status with { Step = "", Error = "", CanRepair = status.Confirms(new BootRepair(status.Target, status.Plan)) };
    }

    public async Task<string> RepairAsync(BootStatus status, Action<string> progress)
    {
        if (Limitation() is { } reason)
        {
            return reason;
        }

        using var process = Start("boot-repair", status.Target, string.Join(',', status.Plan));
        var error = "";
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("STEP:", StringComparison.Ordinal) && BootStatus.IsAction(line[5..]))
            {
                progress(line[5..]);
            }
            else if (line.StartsWith("ERROR:", StringComparison.Ordinal) && line.Length is > 6 and <= 48
                && line[6..].All(char.IsAsciiLetterOrDigit))
            {
                error = line[6..];
            }
        }

        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode == 0 || error.Length > 0 ? error : "repairFailed";
    }

    private static Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(Command)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = "/",
        };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";
        start.Environment["LC_ALL"] = "C";
        start.Environment["DEBIAN_FRONTEND"] = "noninteractive";
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        var process = Process.Start(start) ?? throw new InvalidOperationException("Boot utility failed to start");
        process.StandardInput.Close();
        return process;
    }
}
