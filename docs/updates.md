# Updates from the panel

The panel updates its native package or Docker installation from the selected release channel.

## Release sources

The workflow `.github/workflows/release.yml` publishes releases of `ytreeeeeeeeeeee/amneziageo_server`.
See [release channels](release-channels.md) for the required branch and tag. The workflow builds packages
for x64 and arm64, with a file pack and list beside each panel package, and publishes both architectures of the
server and Update Server images under `ghcr.io/ytreeeeeeeeeeee`. The signed `update.json` names the version,
the images pinned by digest, and the hashes of packages and file lists.

Stable reads the latest stable release. Beta checks the five newest releases for a signed stable or beta manifest.
Test packages are installed locally. Test does not query a feed or fall back to GitHub.



The panel normally checks for a newer release a minute after startup and every 12 hours. Each request can
wait up to 12 seconds and be retried within a total of 60 seconds. A failed check is reported by
`GET /api/update` in `fault`.

| Setting | Default | What it does |
|---|---|---|
| `Update__Channel` | `stable` | `beta` also takes beta releases. `test` is local only. |
| `Update__CheckHours` | `12` | how often the releases are looked over; `0` leaves it to the panel |
| `Update__Repository` | `ytreeeeeeeeeeee/amneziageo_server` | whose releases are read |
| `Update__Manifest` | | the address of an `update.json` read in place of the releases, its signature beside it with `.sig` |
| `Update__Key` | | a file with the public key in PEM, in place of the one the panel carries |
| `Update__Directory` | `update` beside the database | the downloads, the logs and the record of the last update |
| `Update__Docker` | `/var/run/docker.sock` | the socket of the Docker daemon |

Set these values in `server.env`. Saved test feed addresses are ignored.

A test build enables Test under **Settings → Server settings → Update channel** the first time it starts.
The panel keeps eligibility and the selected channel in `update/test-channel`. An installation that
switches to a stable build supporting this feature can still select Test. A server installed from stable
offers the **Receive beta updates** switch until test is enabled.

The command `amneziageo-server update channel` shows the selected channel.
Add `stable`, `beta` or `test` to change it. The API reports it in `channel` and reports test
eligibility in `testAvailable`.

## The routes

| Route | Right | What it does |
|---|---|---|
| `GET /api/update` | `state:read` or `updates:write` | the version that runs, the release newer than it, whether the panel can put it on by itself, how the last update went |
| `POST /api/update/check` | `updates:write` | looks the releases over now |
| `PUT /api/update/channel` | `updates:write` | selects `stable`, `beta` or `test` using `{"channel":"test"}` |
| `POST /api/update/apply` | `updates:write` | `{"version": "<version>"}` moves the panel to the newest release, that one or a newer one; a look older than ten minutes is taken again first, waiting for it at most ten seconds |
| `POST /api/update/seen` | `updates:write` | marks how the last update ended as seen, so the head of `Overview` no longer shows its failure; `409` while an update runs |
| `GET /api/update/backups` | `backup:read`, `access:write` or `updates:write` | lists update backups, newest first |
| `POST /api/update/backups/{id}/rollback` | `updates:write` | restores the selected backup with its matching package or Docker image |
| `DELETE /api/update/backups/{id}` | `updates:write` | removes the selected update backup |

`run` in the answer of `GET /api/update` is the update the panel started last. Its `state` is `running` while the tool
that puts the release on works, `done` when the tool ended well and the panel runs the version it moved to or a newer
one, and `failed` when the tool ended otherwise or the panel stayed on the version it ran; a tool silent for 30 minutes
counts as ended, and as ended well where the panel runs the version it moved to. `seen` tells that its end was marked
seen. Otherwise `run` is left out when the panel runs neither of its two versions, as after the panel was put on
another way.

`blocker` in the answer tells why the panel cannot put a release on by itself:

| `blocker` | Why |
|---|---|
| `manual` | the panel runs neither from the package nor in a container |
| `no-root` | the package runs under a user other than root |
| `no-systemd` | the host carries no `systemd-run` |
| `no-docker` | the container does not reach the socket of the daemon |
| `no-container` | the panel does not find its own container |
| `no-compose` | the container was not started by compose |
| `compose-elsewhere` | a compose file lies outside the directory of the project |
| `no-data` | the data directory is not a mount of the container |

## From the package

The panel puts the package for the architecture of the host together in `update/stage-<version>`. It reads the
list of the files of the package, checks it against the digest in `update.json` and looks for every file among the
files of the release it runs and of its web interface. The files it holds are copied, the others are fetched from
the pack of the release in parts (HTTP `Range`), a few requests in all, and every file is checked against its
digest in the list. Between two releases these are the assemblies of the panel, and the web interface and the
websocket tool where they changed: a megabyte or a few out of about 55.

The panel downloads the whole package instead, checks its digest and unpacks it where the release carries no
list, the files of the release are not served in parts, a file does not match its digest, or more than three
quarters of the package changed; the log of the update says which. A panel before these lists always downloads
the whole package, so the first update onto a release that carries them is whole too.

Each line of the list names one file: its digest, its rights in octal, its size, where it starts in the pack and
how many bytes it takes there, and its path in the package. Each file lies in the pack compressed by gzip on its
own, one after another in the order of the list; `deploy/publish.sh` writes both beside the package.

Then the panel starts `install.sh` of the package apart from itself, through `systemd-run` as the unit
`amneziageo-server-update-<version>`. The script does what it does by hand, see [install.md](install.md): it
stops the server, copies the database aside, starts the new release and goes back to the one before where the
new one does not come up. What it prints goes to `update/<version>.log`, how it ended to `update/<version>.rc`.

## In a container

The container reaches the daemon through its socket, which `compose.yaml` hands it:

```
      - /var/run/docker.sock:/var/run/docker.sock
```

The socket gives the container the host: whoever holds the panel holds the host as well. A host that does not
want that leaves the line out and updates by hand, see [docker.md](docker.md).

The layers of the image go from those that change least to those every release changes: the packages of the
system, the websocket tool, the scripts of the container, the libraries the panel takes, the assemblies of the
panel, its web interface and the menu. The workflow builds the image on the cache of the release before, kept in
the registry as `buildcache-amd64` and `buildcache-arm64`, so a layer whose sources did not change stays the same
layer, and the daemon pulls only the top ones, a megabyte or two. A new base image or new packages of the system
change every layer above them once.

For stable and beta the panel pulls the image by digest. For test it downloads the archive from the test feed,
verifies its SHA-256 digest and loads it through Docker. It tags the image for the Compose project and starts
`amneziageo-server-update-<version>` to move the panel. It stops the panel, captures the stopped database into `backup` of the data directory,
binds that copy to the immutable image ID, and writes `AMNEZIAGEO_TAG=<version>` into `.env` of the project.
It then makes the container over onto the new image through the daemon:
the new one is created with the settings of the one that ran, and the image is all that changes. The old container
waits under its name with the version it ran until the new one comes up healthy. Where that does not happen within
three minutes, the new container goes away, the database and `.env` go back and the old one runs again.

The files of compose are not read, so the update goes through wherever they lie and whatever they name; `.env`
takes the tag so that `docker compose up -d` by hand later starts the same image. The containers of the updates
that ended are removed at the next look.

## Rollback

**Overview → Update backups** shows the date, versions and size of each stored copy. Older copies show the
information available on disk. Rollback requires the matching retained package or Docker image and restores
the database from the specific copy you choose. Confirm the target version before starting the rollback.
After reconnecting, the panel shows the version that is running. An update or rollback in progress blocks
rollback and deletion. The API reports a rollback in `run.rollback` and completes it once the tool succeeds
and the panel reports the target version.

`amneziageo-server rollback` restores the preceding executable or Docker image together with its matching
pre-upgrade database. Package snapshots are bound to the complete release/build directory identity; Docker
snapshots are bound to the immutable image ID, including when two image tags have the same version text.
The tool never chooses a backup merely because it is the newest one.

Before stopping the running service, rollback checks that the target build has its bound database snapshot.
If that copy is missing or belongs to another build, rollback stops with an error and keeps the running
release. Older backups without a build binding remain available for an explicit, verified database restore;
they are not guessed automatically.

After stopping, rollback saves the current database under the current build identity before restoring the
target database. Changes made after the upgrade therefore remain in that saved copy. If the older release
fails to start, the tool restores the current database, executable/image, and update tag. A package can be
switched back to its other retained release with `install.sh --rollback` and the matching saved database.

Snapshots include the SQLite database and its WAL/journal files while the service is stopped. They and the
binding files live in owner-only directories under `backup` and `rollback` beside the database. Snapshots
bound to the retained builds are kept when older unbound backups are pruned. A Docker host and its container
use the same relative snapshot paths, so bind mounts and named volumes can resolve the same binding.

Schema changes can remove old tables, including the routing migration. Returning only the executable while
leaving the newer database in place is not a supported downgrade. Restore a matching database instead of
running Entity Framework `Down` migrations on live server data.

## What the panel shows

The head of `Overview` shows the version of the panel and, beside it, the release newer than it with a link to
its page. An account that holds `updates:write` moves the panel to it with `Update`; the page follows the update
and loads the new panel once it answers. An update that failed stays in the head, with its log, until the next
one; an account that holds `updates:write` hides it with the cross beside it, for every account. An update whose
versions the panel no longer runs is not shown. The directory `update` keeps the logs and the exit codes of the last
five updates; older ones go at the next look at the releases.

## The key of the releases

The stable and beta key is an EC key on the curve P-256, made once:

```
openssl ecparam -name prime256v1 -genkey -noout -out update-signing.pem
openssl ec -in update-signing.pem -pubout -out update-key.pem
```

Before publishing the first server release of the fork, add the private PEM as its GitHub Actions secret
`UPDATE_SIGNING_KEY`. Put the matching public PEM in `UpdateSignature.Published` and in `release_key`
in `deploy/amneziageo-server`. Keep the same signing key for subsequent releases so installed servers can
verify them. `Update__Key` can set the panel's public key at runtime.
