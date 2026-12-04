<p align="center">
  <img src="assets/branding/dl-logo-512.png" alt="DL Launcher Logo" width="120" />
</p>

<h1 align="center">DL Launcher v2.0</h1>

<p align="center">
  <b>Минималистичный, сверхбыстрый лаунчер Minecraft нового поколения</b><br/>
  Zero-Lag архитектура • 100% процедурный 3D-рендер скинов • Единый хаб контента • 16 модульных тем
</p>

<p align="center">
  <a href="https://github.com/dimaladno/DLLauncher/releases/latest">
    <img src="https://img.shields.io/github/v/release/dimaladno/DLLauncher?style=flat-square&color=3B82F6&label=Release" alt="Latest Release" />
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-1E293B?style=flat-square" alt="Platforms" />
  <img src="https://img.shields.io/badge/.NET-8.0%20Avalonia-2563EB?style=flat-square" alt="Tech" />
</p>

---

## Что нового в v2.0

* **Новый минималистичный UI (Linear / Raycast / Prism)** — глубокий обсидианово-тёмный интерфейс (`Midnight` по умолчанию), тонкие `1px` границы, сворачиваемый сайдбар (`5` чётких вкладок: *Играть, Контент, Скины, Аккаунты, Настройки*) и компактный индикатор ОЗУ.
* **Безупречный 3D-рендер скина + плащ** — полностью непрозрачное тело (`transparent: false`), попиксельный второй слой, автоопределение **Slim (3px) / Classic (4px)**, студийный пьедестал, пресеты камеры (`Спереди` / `Сзади` / `360°`) и зум колесом мыши.
* **Единый хаб «Контент»** — Моды, Ресурс-паки, Шейдеры, Сборки и Датапаки с поиском по **Modrinth** и **CurseForge**, установкой оптимизации **«Слабый ПК (FPS)»** в 1 клик, Drag & Drop локальных `.jar`/`.zip` и экспортом/импортом сборок `.dlpack`.
* **16 модульных тем + режим для слабых ПК** — `Midnight`, `Nord`, `Dracula`, `Catppuccin`, `TokyoNight`, `Light`, а также атмосферные темы (`Winter`, `Christmas`, `Aurora`, `Ocean`, `Sakura` и др.). Автоматическая пауза 3D и частиц при скрытии/сворачивании окна.
* **Setup Wizard v2.0** — компактный 5-шаговый установщик с выбором стартовой темы, умным импортом `.minecraft` / TLauncher / Prism, проверкой SHA-256 и привязкой `.dlpack`.
* **4 типа аккаунтов** — Offline, Microsoft (Device Code OAuth), Ely.by и кастомный Authlib-Injector с изоляцией скин-серверов.

---

## Установка

### Windows (рекомендуется)
Скачайте **`DL-Launcher-Setup.exe`** со страницы [Releases](https://github.com/dimaladno/DLLauncher/releases/latest) и запустите мастер установки:
* Установщик сам распакует единственный компактный `DLLauncher.exe`, предложит стартовую тему, профиль ПК и импорт существующих миров/профилей `.minecraft`.

---

### Linux (Ubuntu, Debian, Mint, Fedora, openSUSE, Arch, SteamOS)

Скачайте нужный пакет из [Releases](https://github.com/dimaladno/DLLauncher/releases/latest) или выполните команды для вашего дистрибутива:

#### Ubuntu / Debian / Linux Mint / Pop!_OS (`.deb`)
```bash
curl -fsSL -o dl-launcher_amd64.deb \
  https://github.com/dimaladno/DLLauncher/releases/latest/download/dl-launcher_2.0.0_amd64.deb
sudo apt update && sudo apt install -y ./dl-launcher_amd64.deb
dl-launcher
```

#### Fedora / RHEL / openSUSE (`.rpm`)
```bash
curl -fsSL -o dl-launcher.rpm \
  https://github.com/dimaladno/DLLauncher/releases/latest/download/dl-launcher-2.0.0-1.x86_64.rpm
sudo dnf install -y ./dl-launcher.rpm
# Для openSUSE вместо dnf используйте: sudo zypper install -y ./dl-launcher.rpm
dl-launcher
```

#### Любой Linux / Arch / Manjaro / SteamOS (`.AppImage`)
```bash
curl -fsSL -o DL-Launcher-x86_64.AppImage \
  https://github.com/dimaladno/DLLauncher/releases/latest/download/DL-Launcher-x86_64.AppImage
chmod +x DL-Launcher-x86_64.AppImage
./DL-Launcher-x86_64.AppImage
```
> *Примечание: если на Ubuntu 24.04 AppImage просит FUSE, установите `sudo apt install -y libfuse2` или запускайте с флагом `--appimage-extract-and-run`.*

---

### macOS (Apple Silicon & Intel)

1. Скачайте образ для вашего Mac со страницы [Releases](https://github.com/dimaladno/DLLauncher/releases/latest):
   * **`DL-Launcher-macOS-arm64.dmg`** — для Apple Silicon (M1 / M2 / M3 / M4)
   * **`DL-Launcher-macOS-x64.dmg`** — для Intel Mac
2. Откройте `.dmg` и перетащите **DL Launcher.app** в папку **Applications (Программы)**.
3. Если macOS Gatekeeper показывает предупреждение о неподписанном разработчике, выполните в Терминале одну команду:
```bash
xattr -cr "/Applications/DL Launcher.app"
open "/Applications/DL Launcher.app"
```

---

## Сборка из исходников

Требуется [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```bash
git clone https://github.com/dimaladno/DLLauncher.git
cd DLLauncher
dotnet publish src/DLLauncher/DLLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -o ./publish
```

<p align="center">
  Made by <b>dimaladno</b>
</p>
