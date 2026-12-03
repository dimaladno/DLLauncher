<div align="center">

<img src="assets/branding/DL_logo.svg" alt="DL Launcher Logo" width="128" height="128" />

# DL Launcher

**Минималистичный, сверхбыстрый Minecraft-лаунчер нового поколения, оптимизированный под слабые ПК.**

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-11.2.3-8B44AC?style=for-the-badge)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0EA5E9?style=for-the-badge)](#-установка-и-запуск)
[![Low-End PC](https://img.shields.io/badge/Low--End_PC-Optimized-10B981?style=for-the-badge)](#-оптимизация-под-слабые-пк)
[![License: MIT](https://img.shields.io/badge/License-MIT-34D399?style=for-the-badge)](LICENSE)

</div>

---

## ✨ Возможности (Features)

- **4 типа авторизации (Strategy Pattern + локальное шифрование DPAPI / AES-GCM):**
  - **Offline / Пиратский** — мгновенный старт с детерминированным UUID.
  - **Microsoft (Лицензия)** — официальный OAuth2 + Device Code Flow → Xbox Live → XSTS → Minecraft Services.
  - **Ely.by** — вход по логину/паролю + 2FA (TOTP) или OAuth2 с подгрузкой скинов `skinsystem.ely.by`.
  - **Custom Authlib / Yggdrasil** — автообнаружение `X-Authlib-Injector-API-Location`, совместимость с LittleSkin / Blessing Skin.
- **Встроенный движок синхронизации скинов (Zero-Config):**
  - Поддержка живой 3D-ходьбы персонажа (100% непрозрачные UV-слои, вращение на 360° мышью).
  - Кросс-лицензионный поиск скинов по нику (`Mojang` + `Ely.by` + встроенный локальный сервер `Yggdrasil / CSL / REST`).
  - Автоинъекция `-javaagent:authlib-injector.jar` и `CustomSkinLoader.json`.
- **Все 7 загрузчиков Minecraft из коробки:**
  - `Vanilla`, `OptiFine`, `Fabric` (+ Yarn), `Forge` (включая стекирование **Forge + OptiFine**), `NeoForge`, `Quilt`, `LiteLoader`.
  - Автоподбор и скачивание совместимой **Java 8 / 17 / 21** (Eclipse Temurin).
- **Каталог модов без браузера:**
  - Поиск и установка в 1 клик через **Modrinth API v2** и **CurseForge API v1** (с автопроверкой зависимостей).
  - Поддержка Drag & Drop `.jar`, ресурс-паков и шейдеров прямо в единый корень с лаунчером.
- **Живые сезонные темы и 2026 Motion UI:**
  - **12+ тем** (Зима, Весна, Лето, Осень, Костёр, Ночь/Сияние, Энд, Незер, Deep Dark, Пещеры, Изумруд, OLED, Светлая).
  - **WebP-обои** с Ken Burns зумом, параллаксом курсора и физикой частиц (снег, искры, лепестки, светлячки).
  - Работает системный трей (`DL_logo`) с быстрым запуском игры и сворачиванием к часам.

---

## ⚡ Оптимизация под слабые ПК (Low-End Ready)

DL Launcher изначально спроектирован для быстрой работы даже на бюджетных ноутбуках и старых ПК:

1. **Автодетект железа (`HardwareProfileService`):** при первом запуске определяет число ядер CPU и объём ОЗУ и при `<= 4` ядер или `<= 6 ГБ RAM` автоматически включает **Low-End режим** (либо активируется в 1 клик в `Настройки → Оформление`).
2. **Динамический скейлинг FPS и частиц:** при просадках времени кадра движок плавно снижает плотность частиц (`100% → 65% → 35% → 0%`) и отключает ресурсоёмкие эффекты.
3. **Graceful fallback для блюра и теней:** в режиме слабого GPU тяжёлые полупрозрачные слои, плёночный шум и пульсирующие `BoxShadow` отключаются в пользу плоских цветов без лишнего overdraw.
4. **~0% нагрузки в простое и трее (`PerformanceGovernor`):** при потере фокуса фон ограничивается до `10 FPS`, а при сворачивании в системный трей все таймеры анимации полностью останавливаются.
5. **Lazy Load & WebP:** интерфейс открывается **менее чем за 1 секунду**; встроенный скин-сервер, загрузка версий и кеширование скинов запускаются асинхронно уже после отрисовки главного окна.

---

## 📸 Скриншоты интерфейса

> *Плейсхолдеры — добавьте актуальные скриншоты в `docs/screenshots/` после релиза.*

| Главный экран (3D-скин + мини-бар) | Менеджер аккаунтов и скинов | Фирменный установщик (2026 UI) |
| :---: | :---: | :---: |
| ![Play Screen](docs/screenshots/play.png) | ![Accounts Screen](docs/screenshots/accounts.png) | ![Setup Installer](docs/screenshots/installer.png) |

---

## 🛠 Стек технологий

| Компонент | Технология |
| :--- | :--- |
| **Core & Runtime** | C# 12, `.NET 8.0` (Self-Contained Single-File) |
| **UI Framework** | `Avalonia UI 11.2.3` + `Avalonia.Fonts.Inter` |
| **MVVM & State** | `CommunityToolkit.Mvvm 8.4.0` + реактивный `AccountStateStore` |
| **Installer UI** | `.NET Framework 4.8` WinForms + кастомный 60 FPS GDI+ движок |
| **Графика и ресурсы** | `WebP` обои, pure-vector `DL_logo.svg`, `.ico` + `.icns` |
| **Безопасность** | Локальное шифрование токенов `DPAPI` / `AES-GCM` + `.env` |

---

## 📦 Установка и запуск

### Вариант 1 — Готовая сборка (Releases)
1. Перейдите в раздел **[Releases](../../releases)**.
2. Скачайте **`DL-Launcher-Setup.exe`** (включает сам лаунчер, встроенный скин-сервер и автоустановку в один корень с папкой `mods/`).
3. Запустите установщик, выберите папку и стартовую тему.

### Вариант 2 — Сборка из исходников

Требуется [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
# 1. Клонирование репозитория
git clone https://github.com/dimaladno/DLLauncher.git
cd DLLauncher

# 2. (Опционально) Конфигурация API-ключей и Client ID
cp .env.example .env

# 3. Запуск в режиме разработки
dotnet run --project src/DLLauncher/DLLauncher.csproj
```

Сборка оптимизированного однофайлового `.exe` с tree-shaking (`PublishTrimmed`):

```bash
dotnet publish src/DLLauncher/DLLauncher.csproj -c Release -r win-x64 ^
  --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:PublishTrimmed=true ^
  -p:TrimMode=partial ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true ^
  -o dist_publish
```

Сборка установщика `DL-Launcher-Setup.exe`:

```bat
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
  /target:winexe /optimize+ /out:dist\DL-Launcher-Setup.exe ^
  /win32icon:src\DLLauncher\Assets\dl-logo.ico ^
  /resource:dist\DLLauncher.exe,DLLauncher.exe ^
  /resource:src\DLLauncher\Assets\dl-logo.png,dl-logo.png ^
  src\DLLauncher.Setup\SetupProgram.cs
```

---

## 🗺 Roadmap

- [x] 4 провайдера аккаунтов (Offline, Microsoft, Ely.by, Authlib) + шифрование токенов
- [x] Встроенный Yggdrasil / CSL скин-сервер и 3D-предпросмотр с анимацией ходьбы
- [x] 7 мод-лоадеров + каталог Modrinth / CurseForge без браузера
- [x] Конвертация ассетов в WebP + Low-End оптимизация и системный трей
- [x] Единый векторный брендинг `DL_logo.svg` (`.ico`, `.icns`, UI, Splash, Tray, Setup)
- [ ] Автообновление лаунчера через GitHub Releases API
- [ ] Готовые сборки `.AppImage` (Linux) и `.app` / `.dmg` (macOS)
- [ ] Экспорт и шаринг модпаков в один файл `.dlpack`

---

<div align="center">
Сделано с фокусом на скорость и минимализм • <a href="LICENSE">MIT License</a> • 2026
</div>
