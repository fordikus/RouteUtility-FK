# Zapret FK

Десктопное приложение для Windows 10/11 (**WinUI 3 / .NET 8**, Fluent Design) для управления **Zapret (`winws` / `WinDivert`)**, DNS, системным `hosts`, диагностикой сети и встроенным **Telegram MTProto WebSocket-прокси**.

## Куда заходить и где готовый файл для GitHub

- **`Release\ZapretFK-v1.5.1-win-x64.zip`** — готовый архив для публикации в **GitHub Releases** (внутри уже собранная автономная версия без привязки к .NET Runtime и без отладочных `.pdb`).
- **`Release\ZapretFK-Setup-v1.5.1.exe`** и **`Release\ZapretFK-v1.5.1-x64.msi`** — установщики для Windows (собираются через `Installer\build-installers.bat`).
- **`Release\ZapretFK-Portable\ZapretFK.exe`** — готовая папка программы (можно просто запускать `ZapretFK.exe`).
- **`run.bat`** — быстрый запуск собранного приложения.
- **`build.bat`** — пересборка `Release x64` и автоматическое пересоздание `Release\ZapretFK-v1.5.1-win-x64.zip`.

## Структура проекта

- **`Views\`** — экраны интерфейса (Главная, Диагностика, Телеграм прокси, DNS, Hosts, Обновления, Настройки, О приложении).
- **`ViewModels\`** — логика состояния и команд (`MainViewModel.cs`).
- **`Services\`** — работа с `winws.exe`, `TgWsProxyService`, фоновым демоном прокси (`TgProxyDaemonHost`), DNS, `hosts`, диагностикой и обновлениями.
- **`Assets\`** — иконки приложения, трея и встроенные шрифты.
- **`Bundled\`** — бинарники `winws` / `WinDivert`, списки доменов и базовые стратегии, копируемые при сборке.
- **`ZapretFK.csproj` / `ZapretFK.slnx`** — файлы проекта Visual Studio / .NET 8.
