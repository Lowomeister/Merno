<p align="center">
  <img src="docs/images/banner.png" alt="Merno: настройка Windows 10 и 11 после переустановки" width="100%">
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-5CB8A7?style=flat-square" alt="Windows 10 и 11">
  <img src="https://img.shields.io/badge/.NET-10-5CB8A7?style=flat-square" alt=".NET 10">
  <a href="LICENSE.txt"><img src="https://img.shields.io/badge/%D0%BB%D0%B8%D1%86%D0%B5%D0%BD%D0%B7%D0%B8%D1%8F-GPL--3.0--or--later-5CB8A7?style=flat-square" alt="Лицензия GPL-3.0-or-later"></a>
  <a href="https://github.com/Lowomeister/Merno/releases/latest"><img src="https://img.shields.io/github/v/release/Lowomeister/Merno?style=flat-square&label=%D0%B2%D0%B5%D1%80%D1%81%D0%B8%D1%8F&color=5CB8A7" alt="Последний выпуск"></a>
  <img src="https://img.shields.io/badge/%D1%80%D0%B5%D0%BA%D0%BB%D0%B0%D0%BC%D0%B0%20%D0%B8%20%D1%82%D0%B5%D0%BB%D0%B5%D0%BC%D0%B5%D1%82%D1%80%D0%B8%D1%8F-%D0%BD%D0%B5%D1%82-5CB8A7?style=flat-square" alt="Без рекламы и телеметрии">
</p>

<h3 align="center">Бесплатная программа для настройки Windows 10 и 11 после переустановки</h3>

<p align="center">
  На русском, с открытым кодом. Без аккаунтов, рекламы, телеметрии и фейковых оценок «здоровья ПК».
</p>

<p align="center">
  <a href="https://github.com/Lowomeister/Merno/releases/latest"><strong>⬇ Скачать Merno-Setup.exe</strong></a>
  &nbsp;·&nbsp;
  <a href="#что-умеет">Что умеет</a>
  &nbsp;·&nbsp;
  <a href="#как-начать">Как начать</a>
  &nbsp;·&nbsp;
  <a href="#безопасность">Безопасность</a>
</p>

---

<p align="center">
  <strong>Видно, что меняется</strong> · предпросмотр до запуска и откат
  &nbsp;&nbsp;|&nbsp;&nbsp;
  <strong>Без мусора</strong> · никаких активаторов и обхода TTL
  &nbsp;&nbsp;|&nbsp;&nbsp;
  <strong>Открытый код</strong> · GPL-3.0, можно собрать самому
</p>

## Интерфейс

<table>
  <tr>
    <td width="50%">
      <img src="docs/images/screenshot-home.png" alt="Merno: раздел Обзор">
      <br><sub><b>Обзор</b>: что с ПК, быстрые действия и обновления программ</sub>
    </td>
    <td width="50%">
      <img src="docs/images/screenshot-apps.png" alt="Merno: раздел Программы">
      <br><sub><b>Программы</b>: каталог с иконками, установка пачкой и обновления</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/images/screenshot-clean.png" alt="Merno: раздел Диск">
      <br><sub><b>Диск</b>: сколько места занято, очистка и тяжёлые папки</sub>
    </td>
    <td width="50%">
      <img src="docs/images/screenshot-tweaks.png" alt="Merno: раздел Настройки Windows">
      <br><sub><b>Система → Настройки Windows</b>: превью «До / После», риск и откат</sub>
    </td>
  </tr>
</table>

## Что умеет

Сверху пять вкладок. Поиск по всему приложению открывается на `Ctrl+K` или `Ctrl+F`, назад и вперёд можно прыгать по `Alt+←` / `Alt+→`.

| Раздел | Что внутри |
|---|---|
| **Обзор** | Проверка ПК, диагностика «Почему тормозит» (ничего не меняет, только смотрит), **Мастер настройки** на 4 шага, предпросмотр «Что изменится» и **Мой компьютер** (железо, температуры, герцовка мониторов с автооткатом) |
| **Программы** | Установка из каталога и через `winget`, обновления со счётчиком, удаление (обычное и принудительное), встроенные приложения Windows, **Компоненты и DLL** (VC++, DirectX, .NET, Java) |
| **Диск** | Очистка по категориям с примерным объёмом, кэш браузеров и программ (пароли и вкладки не трогаем), TRIM / дефрагментация, очистка WinSxS (DISM) и поиск тяжёлых папок |
| **Система** | Автозагрузка, драйверы (NVIDIA, AMD, звук, периферия и удаление `oemNN.inf`), обновления Windows (установка, скрытие, удаление KB). В расширенном режиме: 58 настроек Windows и превью контекстного меню |
| **Инструменты** | Быстрое обслуживание (починка Windows, сброс сети, точка восстановления, DNS, перезапуск Проводника), таймер выключения, плитки быстрого доступа, **Откат изменений** и **Журнал** |

**Два режима оптимизации:** **Обычный** (по умолчанию: меньше телеметрии, рекламы и лишних фоновых служб) и **Игровой** (то же самое плюс настройки под игры и питание). Перед запуском всё видно в «Что изменится».

**Оформление:** 9 тёмных тем (есть Новогодняя со снегопадом), 3 иконки на выбор, масштаб интерфейса, плавная прокрутка, экспорт настроек в файл, лимит скорости скачивания и работа в трее.

## Как начать

1. **[Скачай `Merno-Setup.exe`](https://github.com/Lowomeister/Merno/releases/latest)** с GitHub Releases и запусти.
2. **Выбери папку** (по умолчанию `Program Files\Merno`) и открой Merno. Права админа (UAC) программа спросит один раз при запуске.
3. Жми **«Проверить»**, **«Почему тормозит»** или запускай **«Мастер настройки»**. Пока ты сам не подтвердишь, ничего в системе не меняется.

> **Что нужно:** 64-битная Windows 10 или 11 и интернет для загрузок. Для `winget` нужна Windows 10 1809+. .NET уже внутри установщика. Портативной версии нет.

> **Про SmartScreen:** выпуски без подписи Authenticode, так что Windows может поругаться при первом запуске. Качай файл только со страницы выпусков.

<details>
<summary><b>Как проверить файл по SHA-256</b></summary>

<br>

В PowerShell:

```powershell
Get-FileHash .\Merno-Setup.exe -Algorithm SHA256
```

Сверь хеш с полем `setup_sha256` в `version.json` на странице выпуска. Автообновление дополнительно проверяет RSA-подпись.

</details>

## Безопасность

Главное окно Merno работает от админа, чтобы менять настройки системы, драйверы и обновления. Всё, что лезет в обычные пользовательские файлы и ссылки, запускается отдельно и без прав админа.

```mermaid
flowchart LR
    L["Merno.exe · нативный запускатель"] --> A["Окно Merno<br/>от администратора (UAC)"]
    A --> D["C:\ProgramData\Merno<br/>защищённый ACL"]
    A --> S["Реестр, службы, очистка,<br/>winget, драйверы, обновления"]
    A -- "--helper<br/>без прав админа" --> H["Разбор иконок, описаний<br/>и MUIVerb из HKCU"]
    A -- "токен Проводника" --> U["Ссылки, папки, удаляторы HKCU,<br/>отчёты на рабочий стол"]
    G["GitHub Releases"] -- "RSA-подпись + SHA-256" --> A
```

- **Без скрытых правок:** перед оптимизацией видно, что именно поменяется, какой риск и сколько места освободится.
- **Без лишнего:** Merno не отключает обновления Windows, не ставит активаторы и сторонние установщики из каталога, не шлёт телеметрию.
- **Есть откат:** старые значения сохраняются заранее в **Инструменты → Откат изменений**. Подробнее про защиту и ограничения смотри в [SECURITY.md](SECURITY.md).

<details>
<summary><b>Что уходит в сеть</b></summary>

<br>

Телеметрии и аккаунтов нет. Программа лезет в сеть только ради тех разделов, которые ты сам открыл:

| Куда | Когда | Что видит сервис |
|---|---|---|
| GitHub Releases | проверка обновлений при запуске (можно выключить в настройках) | IP и номер версии Merno |
| GitHub (`raw.githubusercontent.com`) | открытие или обновление списка драйверов | IP |
| NVIDIA | страница «Драйверы» на ПК с картой NVIDIA | IP |
| Центр обновления Windows | открытие страницы «Обновления Windows» | запрос к Windows Update |
| GitHub (`microsoft/winget-cli`) | только если на ПК нет `winget` | IP |
| `winget` и сайты поставщиков | установка и обновление программ/драйверов по твоему клику | IP и запрошенный файл |
| Список LoaderSpot | установка Spotify (запускается только с подписью Spotify) | IP |
| Microsoft Store и сервис иконок Google | загрузка иконок программ | IP и название/адрес сайта |
| Telegram и GitHub | только если жмёшь кнопки в «Связаться с нами» | то, что ты отправил |

Отчёт о сбое пишется локально в `C:\ProgramData\Merno` и никуда не уходит без твоего участия.

</details>

<details>
<summary><b>Что можно откатить, а что нельзя</b></summary>

<br>

- **Можно вернуть:** настройки Windows, службы, автозагрузку из реестра и Microsoft Store, состояние приложений Store, лимит скорости скачивания. Контекстное меню возвращается в **Система → Контекстное меню**.
- **Нельзя вернуть:** удалённые программы, очищенные файлы и ярлыки, удалённые из папки автозагрузки.
- Перед серьёзными шагами (удаление драйвера, принудительное удаление программы) Merno предложит сделать точку восстановления.

</details>

<details>
<summary><b>Для разработчиков: сборка и структура проекта</b></summary>

<br>

**Нужно:** Windows x64, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (версия закреплена в `global.json`), Python 3.9+, [Inno Setup 7](https://jrsoftware.org/isinfo.php) и интернет (`build.ps1` качает Zig 0.15.2 в `obj` с проверкой хеша).

```powershell
build.bat                                 # сборка: dist\Merno-Setup.exe и dist\Merno-Setup.zip
check.bat                                 # проверки версий, JSON-каталогов, сборка и тесты
dotnet test Merno.Tests\Merno.Tests.csproj # только тесты (систему не трогают)
```

Скриншоты интерфейса без правок в Windows: `Merno.exe --shot <папка> PageHome,PageTweaks`.

| Папка / файл | Зачем нужно |
|---|---|
| `Core/` | вся логика: настройки, очистка, `winget`, драйверы, обновления, откат, проверка путей и прав |
| `MainWindow.xaml`, `MainWindow/` | интерфейс и страницы |
| `UI/` | UI-хелперы, раскладка и общие контролы (`PageShell`, `FlowColumns`, `TrayIcon` и др.) |
| `Themes/Dark.xaml` | цвета и стили всех тёмных тем |
| `Assets/` | каталоги `apps.json`, `drivers.json`, иконки, шрифты, «Что нового» |
| `Merno.Tests/` | автотесты логики и безопасности (xUnit) |
| `tools/` | установщик Inno Setup, нативный запускатель, скрипты сборки и релиза |
| `docs/` | картинки для README и лицензии сторонних компонентов |

</details>

## Поддержка и участие

Нашёл баг или есть идея? Пиши в [GitHub Issues](https://github.com/Lowomeister/Merno/issues/new/choose) или в Telegram-бот [@Lowomebot](https://t.me/Lowomebot?start=merno). Про уязвимости пиши по инструкции из [SECURITY.md](SECURITY.md).

**Кто делал:** [Lowomeister](https://github.com/Lowomeister) (разработчик) · [Rub1nchik](https://github.com/Rub1nchik702) (компаньон) · [Antigravity](https://antigravity.google) (Google DeepMind, ИИ-помощник)

## Лицензия

Copyright © 2026 Merno contributors. Лицензия [GPL-3.0-or-later](LICENSE.txt), без каких-либо гарантий.

<details>
<summary><b>English license notice и права на название</b></summary>

<br>

> Merno is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. Merno is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.

Название «Merno» и иконка Merno в лицензию не входят: форки нельзя называть Merno и выдавать за оригинал. Обычные неизменённые сборки можно спокойно передавать как есть со ссылкой на этот репозиторий.

Сторонние компоненты и шрифты перечислены в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

</details>
