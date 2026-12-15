# Changelog

Все заметные изменения в **DL Launcher** документируются в этом файле.

## [4.1.1 / Security Overhaul] — Комплексная многоуровневая защита экосистемы

### Безопасность обновлений, целостность и криптография (`Services/Security/`)
- **Подписанные манифесты обновлений (`ReleaseManifestVerifier`):** fail-closed верификация `dl-release-manifest.json` + `.sig` (ECDSA NIST P-256 SHA-256), поддержка ротации и отзыва ключей (`DefaultRevokedKeyIds`), защита от отката и повторного воспроизведения (`data/security-state.json` с HMAC-SHA256), проверка PE/ELF-заголовка и SHA-256; устранена командная инъекция в скриптах самообновления (`UpdateService`).
- **Защита секретов и шифрование (`SecureTokenStore`, `SecurityCryptoService`, `SettingsService`):** формат хранилища `DLV2` (Windows DPAPI + AES-256-GCM с отдельным ключом `data/vault.key` `0600` на Linux/macOS), ротация ключей в 1 клик (`Настройки → Лаунчер → Ротация ключей хранилища`), перенос `CurseForgeApiKey` и RSA-ключа скин-сервера в `tokens.vault`, проверка целостности `config.json.hmac`, шифрованные резервные копии `.dlbackup` (PBKDF2 600 000 итераций + AES-256-GCM).
- **Проверка целостности и журнал аудита (`AppIntegrityService`, `SecurityAuditService`):** сверка SHA-256 `DLLauncher.exe` с `install-manifest.json`, pre-launch проверка SHA-1 игрового клиента и `IsSafeJavaMainClass`, хеш-цепочный журнал событий `data/logs/security.jsonl` с автоматическим редактированием токенов (`SensitiveDataRedactor`).

### Безопасность сети, модов, Java и авторизации
- **Сетевой транспорт (`UrlSecurityGuard`):** принудительный TLS 1.2/1.3 и online revocation check, блокировка удалённого HTTP и `UserInfo` для Authlib / LiteLoader / картинок / загрузок, защита `EmbeddedSkinServerService` (лимит POST 64 КБ, `X-Content-Type-Options: nosniff`, `Cache-Control: no-store`).
- **Анти-брутфорс (`AuthRateLimiter`):** скользящее окно 5 неудачных попыток / 3 мин с экспоненциальной блокировкой 15–240 с.
- **Безопасные моды, модпаки и Java (`PathSecurityGuard`, `ModService`, `ModpackService`, `JavaService`, `SkinService`):** закрыта уязвимость записи файлов по произвольному удалённому имени из API Modrinth/CurseForge и OptiFine; добавлены побайтовые лимиты против zip-бомб, блокировка `.exe`/скриптов и UNIX-симлинков (`0xA000`) при импорте `.dlpack`/`.mrpack`, проверка `SHA-256` модов модпака, официальный SHA-256 Adoptium для Java и `checksums.sha256` для `authlib-injector.jar`; заменено `.cmd`-автозапуска на HKCU `Run`.

### Установщик, сайт и CI/CD
- **`DL-Launcher-Setup.exe` / Uninstaller (`src/DLLauncher.Setup/`):** запрет критических системных путей и NTFS junction/симлинков (`SafeDeleteDirectoryWithoutReparse`), проверка 64-битного PE64-заголовка, устранение подстановки пути в `ScheduleSelfDelete`, журнал `data/logs/installer-security.log`.
- **Официальный сайт (`docs/`):** строгий `<meta Content-Security-Policy>` (`script-src 'self'`), белый список хостов `ALLOWED_RELEASE_HOSTS`, `AbortController` таймаут, `docs/.well-known/security.txt` и `docs/_headers`.
- **CI/CD и зависимости:** исправлен `CVE-2026-39959` (`Tmds.DBus.Protocol` `0.21.3`), включён `NuGetAudit=true`, все actions в workflows закреплены по 40-символьному SHA, минимальные права, добавлены CodeQL SAST (`security.yml`), Dependabot, `actions/attest-build-provenance`, `scripts/New-ReleaseSigningKey.ps1` и `scripts/Invoke-SecurityAudit.ps1`.
- **Документация и тесты:** добавлены `SECURITY.md`, `SECURITY_AUDIT.md`, `SECURITY_ARCHITECTURE.md`, `INCIDENT_RESPONSE.md` и 8 комплексных сценариев безопасности в `SecurityOverhaulTests.cs` (**64/64** тестов).

---
## [4.1.0] — Total Overhaul (ветка `feature/launcher-overhaul`)

### Единый раздел модов, ресурс-паков, шейдеров и датапаков
- `ModService.ScanInstalledModsAsync` теперь сканирует все 4 папки профиля (`mods/*.jar`, `resourcepacks/*.zip`, `shaderpacks/*.zip`, `datapacks/*.zip`, включая `.disabled`) и читает метаданные `pack.mcmeta` (`description`, `pack_format`).
- `ModService.ToggleModAsync` поддерживает включение/выключение как `.jar` ↔ `.jar.disabled`, так и `.zip` ↔ `.zip.disabled`.
- Проверка совместимости (`AnalyzeCompatibility`) корректно пропускает ресурс-паки, шейдеры и датапаки на Vanilla-профилях (без ложных ошибок несовместимости загрузчика).
- В `ModsView` добавлены живой поиск по установленным файлам, фильтры по типам (`Все`, `Моды`, `Ресурс-паки`, `Шейдеры`, `Датапаки`), сортировка (`По имени`, `Сначала вкл.`, `По размеру`, `По типу`), онлайн-сортировка каталога (`Популярные`, `Обновлённые`, `Новые`), бейдж `✓ Установлен`, поиск по `Enter` и безопасное 2-шаговое подтверждение удаления файлов с диска.
- Устранена гонка параллельных сканирований (`ReloadInstalledAsync`) при быстром переключении профилей с помощью `CancellationTokenSource` + `SemaphoreSlim`.

### Надёжность, резервное копирование и безопасность
- Автоматическая ротация резервной копии `config.json.bak` перед каждой атомарной записью конфигурации.
- Защита от повреждения `config.json`: повреждённый файл переносится в карантин `config.json.corrupted.<timestamp>`, а настройки автоматически восстанавливаются из `config.json.bak` без потери профилей и аккаунтов.
- Добавлены **Экспорт настроек** и **Восстановление из бэкапа** в `Настройки → Лаунчер` (с проверкой размера ≤ 2 МБ, валидацией схемы JSON, созданием `config.json.pre-restore.bak` и автоматической очисткой `CurseForgeApiKey` из экспортируемого бэкапа).
- Добавлена **Проверка целостности** (`RunIntegrityCheckAsync`): проверяет `config.json`, директории профиля и обнаруживает битые 0-байтовые `.jar`/`.zip` архивы.
- Добавлено 2-шаговое подтверждение для **Сброса настроек до значений по умолчанию** (без затрагивания миров, модов и скинов на диске).

### Производительность, дизайн и доступность
- Добавлена поддержка системной настройки Windows **«Уменьшение движения»** (`SPI_GETCLIENTAREAANIMATION`) при автоподборе пресета и автонастройке под ПК.
- Повышена базовая непрозрачность поверхностей (`CardOpacity = 0.96`, минимальный альфа-канал карточек `242..255`) для высокой читаемости и чёткой иерархии.
- Оптимизирован `RemoteImageControl`: кэшированные статические кисти/шрифты в `Render()` (без выделений памяти на каждом кадре), ограниченный FIFO-кэш на 160 иконок, очистка при отсоединении от визуального дерева.
- Исправлена утечка подписки `PlayVm.Profiles.CollectionChanged` в `MainWindowViewModel.SyncFromConfig` и устранено повторное переприменение всех кистей темы при изменении несвязанных настроек (например, RAM или автопроверки обновлений).
- Добавлена кнопка быстрого перехода на официальный сайт в верхней панели главного окна.

### Установщик, обновление, восстановление и деинсталлятор (`DL-Launcher-Setup.exe`)
- Полностью переработан Windows Setup Wizard (`src/DLLauncher.Setup/`): 5 экранов (Приветствие, Выбор папки с проверкой свободного места/прав записи и поддержкой кириллицы/пробелов, Параметры, Прогресс с реальным потоковым % + журналом + отменой с откатом, Завершение), манифест Windows 10/11 `asInvoker` (без запроса UAC) и метаданные сборки PE.
- Добавлен режим обслуживания (**Maintenance**) при повторном запуске: автоматическое определение текущей версии, обновление поверх старой версии, **Восстановление (Repair)** (проверка SHA-256 `DLLauncher.exe`, восстановление `config.json` из `.bak`, папок и ярлыков) и переход к удалению.
- Добавлен графический деинсталлятор (`data/installer/DL-Launcher-Uninstall.exe --uninstall`) с выбором **Обычного** или **Полного удаления данных лаунчера** (с явным подтверждением и списком удаляемых каталогов), удалением только созданных установщиком ярлыков (`install-manifest.json`) и жёсткой защитой `game/saves/` и `game/mods/`.
- Усилена безопасность `UpdateService`: проверка доверенных HTTPS-источников GitHub Releases (`IsTrustedReleaseUrl`) и атомарный откат `.prev.bak` при ошибке замены EXE на Windows.

### Официальный сайт (`docs/` — GitHub Pages)
- Сохранена фирменная интерактивная 7-вкладочная демонстрация с 3D-скином (добавлены вкладка текстур и проверка целостности, учёт `prefers-reduced-motion` и пауза в скрытых вкладках).
- Обновлён центр загрузки с реальными датами публикаций, размерами файлов, ссылкой на `SHA256SUMS.txt`, исходный код и честным фолбэком при недоступности GitHub API.
- Добавлены раздел **История обновлений (Changelog)** с реальным переключением версий из GitHub Releases (XSS-безопасный DOM без `innerHTML`), интерактивный **FAQ и помощь** (9 вопросов, поиск, категории) и SEO-артефакты (`robots.txt`, `sitemap.xml`, Open Graph, JSON-LD).

### Тесты и сборка
- Расширен набор xUnit-тестов с 42 до **56 тестов** (`OverhaulReliabilityAndModsTests`), строгая сборка `-p:TreatWarningsAsErrors=true` проходит с 0 предупреждений.
- Обновлён Windows-установщик `DL-Launcher-Setup.exe` и портативный `DLLauncher-win-x64.exe` до `v4.1.0`.

---

## [4.0.2] — Автообновление и веб-витрина
- Видимый бейдж версии (`v4.0.2`) и кнопка проверки обновлений в 1 клик в шапке Настроек.
- Резервный канал проверки обновлений через `releases/latest` + `expanded_assets` HTML при лимитах GitHub API.
- Запущен официальный сайт на GitHub Pages (`https://dimaladno.github.io/DLLauncher/`) с интерактивным симулятором лаунчера и 3D-превью скина.

## [4.0.0] — Редизайн Obsidian Prism и .dlpack
- Новый минималистичный интерфейс главного экрана с 3D-персонажем, Version Picker и палитрой команд `Ctrl+K`.
- 16 встроенных тем + Live-редактор пользовательских `.dltheme.json`.
- Экспорт и импорт модпаков `.dlpack` / `.mrpack` с защитой от ZipSlip.
- Генерация уникальных стартовых никнеймов формата `DL_XXXXXXXXX`.
- Новый графический установщик Windows `DL-Launcher-Setup.exe` и сборки для Linux (`.AppImage`, `.deb`, `.rpm`) и macOS (`.dmg`).