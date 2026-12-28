# AmneziaGeo test feed

The test channel is served from `https://aleksej.ddns.net/amneziageo/test` on srvapp. The `client` and `server` indexes are separate. A test version is an explicit `vX.Y.Z.W-test.N` on the current test source revision. Build and stage the release with the product's local test release scripts.

## Publish and select a release

1. On srvapp, create an upload directory as `bor` with `mktemp -d /var/tmp/amneziageo-test.XXXXXXXX`.
2. Copy the complete contents of the staging directory to that directory. It must contain `update.json` and the files listed in it. The publisher validates all sizes, hashes, version and package variants, then signs the manifest on srvapp.
3. Run `amneziageo-publish-test publish client TAG /var/tmp/UPLOAD` or `amneziageo-publish-test publish server TAG /var/tmp/UPLOAD` on srvapp. Upload directories can be cleaned after a successful publication.
4. Check the HTTPS index and version-specific manifest. Verify the signature and fetch at least one asset from the public endpoint.

```sh
amneziageo-publish-test list client
amneziageo-publish-test list server
amneziageo-publish-test select server v2.0.1.1-test.1
amneziageo-publish-test prune server
```

`select` makes a retained version the current download. Each installed updater still checks its local version before offering a newer one. Existing installations can perform a rollback using their platform's supported rollback or reinstall procedure. The index lists the selected tag first. Download the chosen package under the tag directory. The server CLI also retains its local rollback command.

`/etc/amneziageo-test/publisher.json` sets `max_versions` to 3 per product by default, including the current release. The limit takes effect on publication, selection or `prune`. `prune` keeps the selected release and as many of the newest other releases as the limit permits. A rejected upload leaves the active index in place. A published numeric version is never reused. If no external filesystem is mounted, the publisher fails before writing release data.

## Restore the host setup

- The external disk is mounted at `/mnt/transcend`. The publisher keeps staged output and public files under `/mnt/transcend/amneziageo-test`, with the public tree in `public/`. Publishing is serialized with a lock in `/var/lib/amneziageo-test`. The highest published version of each product is also recorded there.
- Install `amneziageo-publish-test` into `/usr/local/bin` with mode 0755, `publish.py` into `/usr/local/lib/amneziageo-test`, and `publisher.json` and `nginx.conf` into `/etc/amneziageo-test`. Restore the existing root-only `/etc/amneziageo-test/manifest.key` and its paired public key; the public key is pinned in the client and server test updaters.
- Install `amneziageo-test-feed.service` in `/etc/systemd/system`. Create `/var/lib/amneziageo-test` owned by `bor` with mode 0700. Run `amneziageo-publish-test init` as `bor`, then run `systemctl daemon-reload` and `systemctl enable --now amneziageo-test-feed` as root. It starts the existing local nginx image on `nginx_default`, mounts the static feed read-only, and exposes no new host port.
- Install `amneziageo-test.location` alongside the front nginx configuration. Include `/etc/nginx/conf.d/amneziageo-test.location` in the HTTPS `aleksej.ddns.net` server block. Run `docker exec nginx nginx -t` and then `docker exec nginx nginx -s reload`.
- Verify `/amneziageo/test/client/index.json` and `/amneziageo/test/server/index.json`. Each index contains a `releases` array of tags. The two version-specific files are `/<product>/<tag>/update.json` and `/<product>/<tag>/update.json.sig`. The signature is raw RSA PKCS#1 v1.5 over SHA-256 of the exact JSON bytes. Artifacts are resolved relative to the version-specific manifest. Verify manually with `openssl dgst -sha256 -verify manifest.pub -signature update.json.sig update.json`.

Stable and beta builds continue through the public release workflows. Earlier test versions that only check GitHub need one installation of a test build with this feed before they can use it for updates.

## Android signing on srvapp

The client builder produces unsigned APKs for both supported Android ABIs. Copy them to a private staging directory on srvapp. Sign each one into another directory with the same basename:

```sh
amneziageo-sign-test-apk android-unsigned/AmneziaGeo-2.0.1.1-android-arm64.apk android/AmneziaGeo-2.0.1.1-android-arm64.apk
amneziageo-sign-test-apk android-unsigned/AmneziaGeo-2.0.1.1-android-arm.apk android/AmneziaGeo-2.0.1.1-android-arm.apk
```

The signer checks package ID, version, ABI, phone and TV entry points, 16 KiB alignment and the stable APK signing certificate. It signs using the root-only credential directory `/etc/amneziageo-test/android/`. The signing credential stays on srvapp. Pass the signed APKs and their matching `build.json` to the client staging script.

To restore the signer, install `amneziageo-sign-test-apk` in `/usr/local/bin` with mode 0755, and `sign-apk.py` plus the current client `.github/scripts/android_release.py` verification script in `/usr/local/lib/amneziageo-test`. Place Android SDK Build Tools 36.0.0 `aapt2`, `zipalign`, `apksigner` and their supporting libraries in `/usr/local/lib/amneziageo-test/android-sdk`. Restore the existing protected credential directory to root ownership and modes 0700 (directory), 0600 (files).
