# Security Architecture (`SECURITY_ARCHITECTURE.md`)

Многоуровневая архитектура защиты **DL Launcher** (Defense in Depth), при которой компрометация или отказ одного слоя не приводит к обходу защиты остальных компонентов.

---

## 1. Обзор уровней защиты

```
[GitHub Actions CI/CD (SHA-pinned, Minimal Perms, CodeQL SAST, NuGetAudit, SLSA)]
        │  подписывает (опц. secret DL_RELEASE_SIGNING_KEY) + SHA256SUMS + Provenance
        ▼
[Official Releases / GitHub Pages (docs/: Strict CSP, Host Allowlist, HSTS)]
        │  HTTPS + TLS 1.2/1.3 + CRL/OCSP Check
        ▼
[UpdateService + ReleaseManifestVerifier]
        │  ECDSA P-256 + Key Revocation + Anti-Rollback Seq + SHA-256 + PE/ELF Check
        ▼
[DL Setup / Repair / Uninstall (DL-Launcher-Setup.exe)]
        │  Sys-Path Guard + ReparsePoint/Junction Isolation + PE64 + SHA-256 + Data Lock
        ▼
[Runtime Core: AuthRateLimiter ─► SecureTokenStore (DLV2) ─► AppIntegrityService ─► SecurityAuditService]
        │                                       │                        │
        ▼                                       ▼                        ▼
[EmbeddedSkinServerService]           [Modpack / Mod / Java / Loader]   [config.json.hmac + .dlbackup]
(Loopback, Vaulted RSA, 64KB Cap)     (PathGuard, ZipBomb, Exec-Block)  (PBKDF2 600k + AES-256-GCM)
```

---

## 2. Ключевые защитные механизмы по подсистемам

### 2.1 Криптографические примитивы (`SecurityCryptoService`)
- Используются **исключительно стандартные примитивы .NET BCL**:
  - **Хеширование паролей / парольных фраз:** `Rfc2898DeriveBytes.Pbkdf2` (HMAC-SHA256, `600 000` итераций, случайная 128-битная соль) + сравнение за постоянное время `CryptographicOperations.FixedTimeEquals`.
  - **Аутентифицированное шифрование:** `AesGcm` (256-битный ключ, 96-битный случайный nonce, 128-битный тег аутентификации, версия формата `DLENC2`).
  - **Контроль целостности конфигурации и состояния безопасности:** `HMACSHA256` и `SHA256`.

### 2.2 Хранение секретов и ротация ключей (`SecureTokenStore`, `SettingsService`)
- Токены OAuth/Yggdrasil, `CurseForgeApiKey` и приватный RSA-ключ локального скин-сервера не записываются в `data/config.json`, `.bak` или `.pem`.
- На **Windows** хранилище `data/tokens.vault` (формат `DLV2`) защищается системным API **Windows DPAPI** (`DataProtectionScope.CurrentUser` с дополнительной энтропией домена приложения).
- На **Linux / macOS** содержимое `data/tokens.vault` шифруется **AES-256-GCM** на случайном 256-битном ключе, хранящемся отдельно в `data/vault.key` с POSIX-правами `0600` (`UserRead | UserWrite`), с прозрачной миграцией старых хранилищ `DLV1`.
- Кнопка **Настройки → Лаунчер → Ротация ключей хранилища** (`RotateVaultKeyAsync`) перегенерирует ключ (на POSIX) / перешифровывает все аккаунты и секреты с увеличением `keyVersion`.
- Экспорт расширенных бэкапов `.dlbackup` шифруется парольной фразой через `EncryptWithPassphrase` (PBKDF2 600k + AES-256-GCM).

### 2.3 Цепочка обновлений (`UpdateService`, `ReleaseManifestVerifier`)
- Загрузка разрешена только с доверенных HTTPS-доменов (`github.com/dimaladno/DLLauncher/...`, `*.githubusercontent.com`) по TLS 1.2/1.3.
- `ReleaseManifestVerifier` работает по принципу **fail-closed**:
  1. Проверка наличия привязанных публичных SPKI-ключей (`DefaultTrustedPublicKeysSpki`).
  2. Проверка, что `keyId` не входит в список отозванных (`DefaultRevokedKeyIds`).
  3. Проверка цифровой подписи **ECDSA NIST P-256 (SHA-256)** файла `dl-release-manifest.json.sig` (ASN.1 DER / IEEE P1363).
  4. Проверка антиотката и защиты от повторного воспроизведения: `version > currentVersion`, `version >= minAllowedVersion`, `sequence > highestVerifiedSequence`. Значение `highestVerifiedSequence` сохраняется в `data/security-state.json` под защитой HMAC-SHA256.
  5. Точная сверка длины загруженного потока, `SHA-256`, заголовка исполняемого файла (`PE`/`ELF`) и резервное копирование с откатом (`.prev.bak`).
  6. Скрипт замены EXE/AppImage передаёт пути только через переменные окружения / позиционные аргументы без подстановки строк в оболочку.
- **Где хранятся ключи:** приватный ключ подписи создаётся скриптом `scripts/New-ReleaseSigningKey.ps1` **за пределами репозитория** и загружается только в GitHub Actions Secret `DL_RELEASE_SIGNING_KEY`.

### 2.4 Целостность клиента, игры и аудит (`AppIntegrityService`, `SecurityAuditService`)
- При проверке целостности (`AppIntegrityService.RunFullVerificationAsync`):
  - сравнивается SHA-256 `DLLauncher.exe` с `data/installer/install-manifest.json` (с учётом обновления версии, чтобы легитимные обновления не вызывали ложных срабатываний);
  - проверяется HMAC `data/config.json.hmac`;
  - верифицируется криптографическая цепочка хешей (`seq|utc|event|severity|details|prevHash`) в `data/logs/security.jsonl`;
  - сканируются архивы модов, ресурс-паков и кэш `authlib-injector.jar`.
- Перед запуском Minecraft (`GameLaunchService`) выполняются:
  - проверка SHA-1 базового клиентского JAR и библиотек (`VerifyGameFilesSha1Async`);
  - валидация Java `MainClass` по строгому белому списку символов (`IsSafeJavaMainClass`);
  - редактирование всех токенов из логов процесса через `SensitiveDataRedactor`.

### 2.5 Архивы, моды и установщик (`PathSecurityGuard`, `InstallerEngine`)
- **Моды и модпаки (`.dlpack`, `.mrpack`):**
  - фильтрация имён загружаемых файлов (`IsSafeSingleFileName`), запрет обхода каталогов (`IsPathInside`);
  - потоковый подсчёт реально распакованных байт против zip-бомб с поддельным заголовком;
  - блокировка UNIX-симлинков (`0xA000`) и опасных исполняемых файлов (`.exe`, `.bat`, `.ps1`, `.cmd`, `.vbs`, `.lnk` и т.д.) в модпаках;
  - верификация `SHA-256` модов по манифесту модпака, Adoptium API SHA-256 для Java и `checksums.sha256` для `authlib-injector.jar`.
- **Setup / Repair / Uninstaller (`DLLauncher.Setup`):**
  - запрет системных путей (`C:\`, `Windows`, корневые папки `Program Files` / профиля) и символических ссылок/junctions в дереве пути;
  - проверка 64-битного PE-заголовка (`0x8664`/`0xAA64`) и SHA-256 при установке и Repair;
  - `SafeDeleteDirectoryWithoutReparse` в деинсталляторе удаляет саму точку перехода без обхода целевой папки и никогда не удаляет пользовательские файлы в `game/`.

### 2.6 Веб-сайт и CI/CD (`docs/`, `.github/workflows/`)
- В `docs/index.html` внедрён CSP (`script-src 'self'`, `object-src 'none'`, `form-action 'none'`), `Referrer-Policy` и `docs/.well-known/security.txt`. В `docs/app.js` действует строгий белый список доменов `ALLOWED_RELEASE_HOSTS` и таймаут `AbortController`.
- В workflows `.github/workflows/{release,pages,security}.yml` все actions зафиксированы по SHA коммитов, `permissions` ограничены по принципу наименьших привилегий, включены CodeQL SAST (`csharp`, `javascript-typescript`), Dependabot и SLSA Provenance.