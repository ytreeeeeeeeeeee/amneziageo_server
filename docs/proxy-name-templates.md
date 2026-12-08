# Name templates

The panel's **Settings → Data and templates → Name templates** page contains the existing client
configuration name template and a separate proxy name template. Both use
case-insensitive substitutions in braces and provide a preview from an existing
record. Unknown substitutions and control characters are rejected; a template
contains at most 128 characters.

The proxy template uses:

| Substitution | Value |
| --- | --- |
| `{HOST}` | Public proxy host, or the hello request host for a legacy empty host |
| `{PROXY}` | Stored proxy name |
| `{TRANSPORT}` | `websocket`, `http`, or `quic` |
| `{ID}` | Proxy ID |
| `{PORT}` | Public proxy port |
| `{PATH}` | Proxy path without surrounding slashes |

For example, `{HOST}-{TRANSPORT}-{PROXY}` produces
`cdn.example-http-office` for an HTTP proxy named `office` at `cdn.example`.
An empty substitution drops the following separator using the same rules as
client configuration names. An empty result uses the original proxy name.
Published names are limited to 64 UTF-16 code units for compatibility with
existing clients; truncation preserves surrogate pairs.

The default is `{PROXY}-{HOST}-{TRANSPORT}`. A new record starts with the name
`proxy`. A stored name is required and must be unique within its transport.
The mask supplies the display name in the panel list and the `name` in both
hello catalogs. The saved name is still the value of `{PROXY}`. Credentials,
listener settings and catalog IDs remain associated with the same record.

`GET /api/panel` includes `proxyNameTemplate`.
`PUT /api/panel` accepts the field; omission preserves the saved value for older
callers, and an explicit empty string resets the default.
`GET /api/panel/proxy-names` returns public preview values using the existing
`NameSample` shape. These routes retain the panel's existing permissions:
`state:read` for reading and `access:write` for saving.
