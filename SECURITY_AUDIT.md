# Security Audit Report (`SECURITY_AUDIT.md`)

Полный аудит безопасности экосистемы **DL Launcher** (`DLLauncher`, `DLLauncher.Setup`, `UpdateService`, сайт `docs/`, CI/CD и пользовательские данные) с фиксацией выявленных проблем, реализованных мер защиты и проверенных результатов тестирования.

---

## 1. Область аудита и архитектура проекта

- **Desktop-клиент:** `.NET 8 + Avalonia 11.2.3` (`src/DLLauncher/`)
- **Установщик, Repair и деинсталлятор (Windows):** `.NET Framework 4.x / Windows Forms` (`src/DLLauncher.Setup/`)
- **Система обновлений:** `UpdateService` + `ReleaseManifestVerifier` (ECDSA P-256 + антиоткат + SHA-256)
- **Официальный сайт:** статический лендинг GitHub Pages (`docs/`)
- **CI/CD и зависимости:** `.github/workflows/{release,pages,security}.yml`, NuGet
- **Примечание по Backend/API:** проект не имеет собственного выделенного сервера и базы данных; сетевые запросы выполняются напрямую к публичным API (Mojang/Microsoft/Xbox, Ely.by, Modrinth, CurseForge, Adoptium, GitHub Releases) и локальному loopback скин-серверу (`127.0.0.1`).

---

## 2. Реестр выявленных проблем и исправлений

### Критические (Critical)

| ID | Проблема | Где обнаружена | Риск | Реализованное исправление и статус |
| --- | --- | --- | --- | --- |
| **AUD-C1** | Произвольная запись файла по удалённому имени `filename` из ответа Modrinth / CurseForge без проверки пути | `ModService.cs` | Перезапись произвольных файлов через `../` в имени файла | **Исправлено:** строгая валидация `PathSecurityGuard.IsSafeSingleFileName(filename, ".jar", ".zip", ".litemod")`, проверка `UrlSecurityGuard.ValidateHttpsUrl`, контроль `PathSecurityGuard.IsPathInside(targetDir, destPath)`. |
| **AUD-C2** | Исполнение самообновления без криптографически подписанного манифеста и антиотката (опциональный `SHA256SUMS.txt` пропускался при таймауте) | `UpdateService.cs` | Подмена релизного бинарника / downgrade-атака | **Исправлено:** fail-closed верификация `dl-release-manifest.json` + `.sig` (ECDSA P-256 через `ReleaseManifestVerifier`), проверка отзыва ключей (`DefaultRevokedKeyIds`), монотонного `sequence` (`data/security-state.json` с HMAC), `size`, `SHA-256`, заголовка PE/ELF; удалён fail-open пропуск ошибок `SHA256SUMS.txt`. |
| **AUD-C3** | Интерполяция путей в аргументы `cmd.exe` / bash-скрипта при самообновлении и самоудалении деинсталлятора | `UpdateService.cs`, `InstallerEngine.Maintenance.cs` | Командная инъекция через спецсимволы пути (`&`, `|`, `%`, quotes) | **Исправлено:** отказ при `ContainsCmdShellMetacharacters`, передача путей через `EnvironmentVariables` (`DL_UPD_*`, `DL_UNINST_*`) и позиционные `ArgumentList` bash/explorer.exe. |

### Высокие (High)

| ID | Проблема | Где обнаружена | Риск | Реализованное исправление и статус |
| --- | --- | --- | --- | --- |
| **AUD-H1** | Транзитивная уязвимость High в зависимости Avalonia/DBus (`GHSA-xrw6-gwf8-vvr9` / `CVE-2026-39959`), отключение `<NuGetAudit>` в сборках CI и csproj | `DLLauncher.csproj`, `release.yml` | Наличие известного CVE в Linux D-Bus транспорте | **Исправлено:** зафиксирован пакет `Tmds.DBus.Protocol` `0.21.3`; включены `NuGetAudit=true`, `NuGetAuditMode=all`, `NuGetAuditLevel=moderate` в проектах и CI; `dotnet list package --vulnerable` возвращает 0 уязвимостей. |
| **AUD-H2** | Хранение API-ключа `CurseForgeApiKey` в открытом виде в `data/config.json` и `.bak`, а приватного RSA-ключа скин-сервера в открытом `yggdrasil-key.pem` | `SettingsService.cs`, `EmbeddedSkinServerService.cs` | Утечка секретов при чтении конфига или копировании папки | **Исправлено:** `CurseForgeApiKey` очищается перед записью на диск и хранится в `data/tokens.vault` (DPAPI / AES-256-GCM с ключом `data/vault.key` `0600`); приватный ключ RSA перенесён в `tokens.vault` с удалением legacy `.pem`; добавлен `config.json.hmac`. |
| **AUD-H3** | Неконтролируемый переход по NTFS Junction / символическим ссылкам при деинсталляции и распаковке архивов + распаковка исполняемых дропперов | `InstallerEngine.Maintenance.cs`, `ModpackService.cs` | Удаление или перезапись файлов за пределами целевой папки | **Исправлено:** проверка `FileAttributes.ReparsePoint` в `InstallerEngine` перед удалением (`SafeDeleteDirectoryWithoutReparse`) и запрет системных корней (`C:\`, `Windows`, `ProgramFiles` root); реальный побайтовый подсчёт распаковки + блокировка `.exe/.bat/.ps1/...` и Unix-симлинков (`0xA000`) в `ExtractArchiveSafelyAsync`; добавлена проверка `manifest.Mods[].Sha256`. |
| **AUD-H4** | Загрузка Java JRE (Adoptium), `authlib-injector.jar` (`-javaagent`) и OptiFine `launchwrapper` без проверки SHA-256 и безопасной распаковки | `JavaService.cs`, `SkinService.cs`, `OptiFineProvider.cs` | Выполнение нецелостного/подменённого агента или JRE | **Исправлено:** запрос официального Adoptium API `/v3/assets/latest/...` с обязательным SHA-256 и `ExtractArchiveSafelyAsync`; обязательная проверка `checksums.sha256` и целостности ZIP для `authlib-injector.jar`; проверка имени/границ для `OptiFine` и `VersionService`. |
| **AUD-H5** | Выполнение команд автозапуска через генерацию `.cmd` в папке `Startup` + прямое открытие невалидированных URL в `Process.Start` | `SettingsService.cs`, ViewModels | Выполнение командного файла из автозагрузки и небезопасные схемы URI | **Исправлено:** замена `.cmd` на безопасную запись в HKCU `Run` с проверкой пути и удалением legacy `DLLauncher.cmd`; замена всех вызовов открытия ссылок и папок на `UrlSecurityGuard.SafeOpenExternalUrl` / `SafeOpenDirectory`. |

### Средние и низкие (Medium / Low)

| ID | Проблема | Где обнаружена | Реализованное исправление и статус |
| --- | --- | --- | --- |
| **AUD-M1** | Запись сырых HTTP-ответов OAuth/Yggdrasil и исключений без редактирования токенов в `auth.log`, `launcher.log`, `crash.log` | `AuthProviders`, `LauncherLogger.cs`, `Program.cs`, `GameLaunchService.cs`, `CrashReportWindow` | **Исправлено:** сквозная фильтрация через `SensitiveDataRedactor.Redact(...)` + новый хеш-цепочный аудит-журнал `data/logs/security.jsonl` (`SecurityAuditService`). |
| **AUD-M2** | Разрешение remote `http://` для кастомных Authlib/LiteLoader/SkinServer и отсутствие явного ограничения TLS 1.2/1.3 и `UserInfo` в URL | `CustomAuthlibAuthProvider`, `LiteLoaderProvider`, `RemoteImageControl`, `DownloadService` | **Исправлено:** `UrlSecurityGuard.CreateSecureHttpClient` (`SslProtocols.Tls12 \| SslProtocols.Tls13`, online revocation check); HTTPS-обязательность для удалённых URL (HTTP только `127.0.0.1`/`localhost`). |
| **AUD-M3** | Отсутствие rate-limiting при подборе паролей в провайдерах входа и отсутствие защиты HTTP-сервера скинов от DoS/mime-sniffing | `AuthService.cs`, `EmbeddedSkinServerService.cs` | **Исправлено:** `AuthRateLimiter` (5 ошибок / 3 мин → экспоненциальная блокировка 15с..240с); лимит POST 64 КБ и заголовки `X-Content-Type-Options: nosniff`, `Cache-Control: no-store`. |
| **AUD-M4** | Незафиксированные теги (`@v4/@v5`) в GitHub Actions, нефиксированный `continuous` `appimagetool`, избыточные права `contents: write` на все job | `.github/workflows/release.yml`, `pages.yml` | **Исправлено:** пиннинг всех actions на полные 40-символьные SHA коммитов, `permissions: {}` на верхнем уровне, пиннинг `appimagetool` v1.9.1 с SHA-256, `attest-build-provenance`, `security.yml` (CodeQL SAST) и `dependabot.yml`. |
| **AUD-M5** | На сайте `docs/` проверка URL состояла только из `.startsWith('https://')`, отсутствовал `<meta Content-Security-Policy>` и `.well-known/security.txt` | `docs/index.html`, `docs/app.js` | **Исправлено:** строгий CSP (`script-src 'self'`, `object-src 'none'`, `form-action 'none'`), `Referrer-Policy`, жёсткий allowlist хостов в `isSafeHttpsUrl`, таймаут 8 с (`AbortController`), `.well-known/security.txt`, `_headers`. |

---

## 3. Проверка истории Git на утечки секретов

- Проведена проверка дерева репозитория и всей истории коммитов (`git rev-list --all`, шаблоны приватных ключей PEM, `ghp_`, `github_pat_`, `AKIA`, `xox*`): **утечек реальных секретов не обнаружено**. Отслеживается только шаблон `.env.example`.

---

## 4. Результаты проверок

- **`dotnet test DLLauncher.sln -c Release -p:TreatWarningsAsErrors=true -p:NuGetAudit=true`:** **64 / 64** тестов пройдено (включая `SecurityOverhaulTests`), 0 предупреждений, 0 уязвимостей NuGet.
- **`./scripts/Invoke-SecurityAudit.ps1`:** **0 нарушений** по секретам, небезопасным URL, SHA-пиннингу workflows, CSP сайта и NuGet CVE.
- **`csc.exe /warnaserror+` + практический прогон `DL-Launcher-Setup-Test.exe`:** подтверждены блокировка `C:\Windows`, установка в путь с кириллицей и пробелами, восстановление (Repair) подменённого `DLLauncher.exe` и безопасность очистки при атаке NTFS Junction (внешний каталог и `game\saves\` сохранены).
- **Живой аудит сайта `docs/` через headless Chrome DevTools Protocol (`1440x900` и `390x844`):** `0` нарушений CSP, `0` JS-ошибок/исключений, `overflow: false`.