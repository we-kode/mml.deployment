# Installer

Guides admins through new installations, updates, settings, backups and exports, in the browser or the terminal. How to use it is described in the [documentation](https://we-kode.github.io/mml.project/setup/backend/installer).

| Path | Content |
| --- | --- |
| `mml.sh` | Starts the image on the server, installs Docker if it is missing, finds the folders of the installation |
| `Installer/` | The tool: engine, terminal and web UI (.NET 10, no packages, no build step for the UI) |
| `Installer.Test/` | Tests, also of all data files |
| `data/` | Versions, settings, questions, passwords, guides and texts |
| `known-files.sh` | Creates `data/known-files.json` from the git tags. The pipeline runs it for every image |
| `integration-test.sh` | Installs a real backend on a test server |

## New release

The code does not change. Update the data:

1. **Version:** add `data/versions/<version>.json` with the images, also if only the deployment files changed. The highest version belongs to the deployment files of the repository.
2. **Upgrade steps:** add what admins have to change to the `steps` of the version, and `questions`, if a decision is needed. Everything, which can not be automated, is a `manual` step with a link.
3. **Settings:** add new variables of `.env` or `docker-compose.yml` to `data/settings.json`, either as field with the version as `from`, so older installations do not offer it, or to `internal`. A test fails for unknown variables.
4. **Files:** add new deployment files to `data/files.json`.
5. Newer versions of PostgreSQL, Redis, RabbitMQ and nginx are found at Docker Hub. The versions in `images` and `postgresMajor` are shown as tested with MML, so raise them only after a test.
6. Release Identity and Media first, then tag this repository with the version. The pipeline tests and publishes `w3kod3/wekode.mml.installer`.

## Steps

| Type | Fields | Effect |
| --- | --- | --- |
| `env.set`, `env.remove`, `env.rename` | `key`, `value` | Changes `.env` and keeps comments and order |
| `json.set`, `json.remove`, `json.rename` | `service`, `key`, `value` | Changes the appsettings of `identity` or `media`. Comments in the file are lost |
| `dir.create` | `path`, `mode` | Creates a folder of the user of the services |
| `certs.trust` | `path` | Copies the root certificates of the server, if the file is missing |
| `sql` | `service`, `value` | Runs a statement as root database user |
| `restart` | `services` | Recreates services |
| `check.queue`, `check.url` | `key` or `value` | Stops, if a queue is not empty or an address is not reachable |
| `manual` | `title`, `docs` | Is shown to the admin |

- Every step can run twice, because an interrupted update continues.
- `phase` is empty while the services are stopped, `database` when only the database runs and `after` when everything works again.
- `when` contains conditions with `is` or `not`, all have to match.
- `pull` lists images, which are loaded before the services are stopped.
- Placeholders: `{answer:key}`, `{env:KEY}`, `{path:KEY|default}`, `{json:service:path}`, `{dir}`, `{pgMajor}`, `{pgVector}`.
- Texts are English and German. For another language add `data/texts/<language>.json`, the language to all texts of the data files and to `wwwroot/js/texts.js` and the menu in `app.js`.

## Development

```bash
dotnet test --project Installer.Test
docker build -f installer/Dockerfile -t wekode.mml.installer:dev .   # in the root of the repository
MML_INSTALLER_IMAGE=wekode.mml.installer:dev sh installer/mml.sh ui   # on a Linux test server
```

The icons are a subset of Material Symbols Rounded. A new icon needs a new file `material-symbols-rounded.woff2` with all names used in `wwwroot/js`.

## Questions

Settings are stored in their `targets`: `env:KEY`, `identity:path`, `media:path` or `file:path`. The first one is shown. Passwords are never sent to the browser. Fields with `advanced` are shown in the closed section for experts, `format` (`json` or `yaml`) checks a document. New values of the default appsettings of Identity and Media need a field as well, all others can be changed in the whole `appsettings.json`.

The fields in `data/install.json`, `passwords.json`, `settings.json`, the versions and guides have a `type`: `text`, `number`, `port`, `password`, `bool`, `choice`, `list` (separated by commas), `document` (text or a file), `merge` (combines two versions of a file) or `info`, which only shows its help. A `choice`, whose options have a `help`, is shown as list with explanations. `section` groups fields below a heading. A field may only depend on answers of fields before it.

## Security

The tool controls Docker and thereby the whole server. Keep these rules:

- The web UI only answers to addresses of the local network and to a session opened with the one-time code of the shell. It uses https with a self-signed certificate, which is created for every start and never stored. The shell shows its fingerprint. With `--local` it uses http, because the SSH tunnel encrypts the connection.
- Requests contain answers to known questions only. They are validated on the server and never become part of a shell command or SQL statement.
- The folder `/etc/letsencrypt` is only mounted, if certbot is used on the server. The tool copies the selected certificate and adds one hook, which copies it again after a renewal.
- Secrets are created on the server. They are not part of the journal, the logs, arguments of programs or answers of the web UI, except the app keys after an installation.
