using AmneziaGeo.Server.Cli;
using AmneziaGeo.Server.Cli.Commands;

var arguments = new Arguments(args);
var ct = CancellationToken.None;

if (arguments.At(0) is null)
{
    return Usage();
}

if (arguments.At(0) == "backup")
{
    return BackupCommands.Run(arguments);
}

if (arguments.At(0) == "family")
{
    return FamilyCommand.Run(arguments);
}

if (arguments.At(0) == "device")
{
    return DeviceCommands.Run(arguments);
}

if (arguments.At(0) == "bootstrap")
{
    return await BootstrapCommand.RunAsync(arguments, ct).ConfigureAwait(false);
}

using var context = Context.Open(arguments.Value("db"));

return arguments.At(0) switch
{
    "init" => await LoginCommands.InitAsync(context, arguments, ct).ConfigureAwait(false),
    "login" => await LoginCommands.LoginAsync(context, arguments, ct).ConfigureAwait(false),
    "refresh" => await LoginCommands.RefreshAsync(context, arguments, ct).ConfigureAwait(false),
    "whoami" => await LoginCommands.WhoAsync(context, ct).ConfigureAwait(false),
    "user" => await UserCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "role" => await RoleCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "token" => await TokenCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "import" => await ImportCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "endpoint" => await EndpointCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "panel" => await PanelCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "certificate" => await CertificateCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "subscriptions" => await SubscriptionCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "dns" => await DnsCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "update" => await UpdateCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "geo" => await GeoCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "preset" => await PresetCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "routing" => await RoutingCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    "template" => await TemplateCommands.RunAsync(context, arguments, ct).ConfigureAwait(false),
    _ => Usage(),
};

static int Usage()
{
    Terminal.Fail("""
        usage:
          amneziageo-server init [--user <login>]      make the first administrator
          amneziageo-server bootstrap --file <json>   initialize a fresh container
          amneziageo-server login [--user <login>]     sign in and print the tokens
          amneziageo-server refresh <token>            trade a refresh token for a pair
          amneziageo-server whoami                     what the panel makes of this host account
          amneziageo-server user list | add | passwd | role | enable | disable | remove
          amneziageo-server role list | add | set | remove
          amneziageo-server token list | add | revoke
          amneziageo-server import endpoint | peers | clients
          amneziageo-server endpoint list | open <name> | close <name> | default <name>
          amneziageo-server panel show | get <name> | set <options> | reset
          amneziageo-server certificate list | add | replace <id> | remove <id>
          amneziageo-server certificate issue --name <name> --names <dns-or-ip,...> --days <days>
          amneziageo-server certificate bindings | bind <id> | unbind <id>
          amneziageo-server certificate manifest <file> --transport <tcp|quic> --port <port>
          amneziageo-server subscriptions show | get <name> | set --opened on | off
          amneziageo-server dns show | get <name> | set [--enabled on | off] [--upstreams <servers> | default] [--files <choice>] [--files-dns <servers>]
          amneziageo-server update status | check | apply [--beta]
          amneziageo-server geo update                 download the geo sources of the panel now
          amneziageo-server preset list | set <name> --readonly on | off
          amneziageo-server routing defaults           restore bundled address groups and presets
          amneziageo-server routing export <file>      write the routing of the panel to a file
          amneziageo-server routing import <file> [--apply]
                                                       take a routing file in, showing the plan first
          amneziageo-server template list | set <name> --presets-only on | off
          amneziageo-server backup check <file> [--restore]
                                                       check a backup and optionally its assigned TLS files
          amneziageo-server family [name]              resolve a netlink family
          amneziageo-server device list                name the amneziawg interfaces
          amneziageo-server device show [name]         read an interface with its peers
        """);

    return 2;
}
