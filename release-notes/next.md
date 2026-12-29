## Stackroot (unreleased)

Working draft for the next version. When you ship, copy this content to `release-notes/{Version}.md`.

**Current target:** **0.3.11** (notes in `release-notes/0.3.11.md`).

### Draft notes (0.3.11)

## Stackroot 0.3.11

Download and run `Stackroot-Setup-0.3.11.exe` on **Windows 10/11 (64-bit)**. Update over **0.3.10** — sites, databases, and settings are kept.

### Services and PHP

- **PHP list leads with the newest of each line** — the install list shows the latest non-deprecated build of each PHP line first (8.6, 8.5, 8.4, and the rest) using semantic version ordering (`8.4.10` sorts ahead of `8.4.9`), followed by older patches below a non-selectable `-- old versions --` divider.
- **PHP pools recover on their own after repeated crashes** — if `php-cgi` crashes several times in a row, Stackroot pauses rapid restarts and automatically retries after a short cooldown instead of leaving sites offline until a manual restart.
- **Resilient package and app update downloads** — corrupted cached package archives are deleted and re-downloaded automatically instead of failing repeatedly, and in-app updates verify the installer's SHA-256 checksum while streaming large installers without a fixed 60-second time limit.

### Databases and Settings

- **Same database name across engines** — you can create, back up, restore, import, and delete databases that share a name across MySQL, MariaDB, PostgreSQL, and MongoDB without one engine affecting another.
- **PostgreSQL and MariaDB reliability** — creating, dropping, and restoring PostgreSQL databases now passes your saved PostgreSQL password and stops cleanly on SQL errors, and MariaDB credential sync no longer passes MySQL-only dump flags.
- **Database and PHP settings stay intact on save** — saving MySQL or MariaDB credentials or changing service ports no longer resets saved PostgreSQL and MongoDB credentials or custom PHP version selections.

### Sites, Scheduling, and Local DNS

- **Standard 5-field cron expressions** — scheduled tasks support steps (`*/5`), ranges (`1-5`), lists (`1,15`), month names (`JAN`–`DEC`), weekday names (`SUN`–`SAT` and `7` for Sunday), and standard day-of-month or day-of-week matching when both fields are specified.
- **Cleaner `.test` DNS and uninstaller cleanup** — local `.test` DNS answers stay well-formed for modern DNS clients, and uninstalling Stackroot prompts to remove the background `.test` DNS service and Windows DNS routing rules cleanly.
- **Sites page opens without an empty flash** — the sites list shows a short loading state, then keeps your sites and PHP or Node choices in place when you come back to the page.
- **Smoother UI, translations, and shutdown** — readable dialog details, full translation parity across all 14 supported languages, and clean app exit when site thumbnails or background tools are active.

### Upgrading from 0.3.10

Your sites, databases, and settings are preserved. No manual steps required.
