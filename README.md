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

<h3 align="center">Бесплатная настройка Windows 10 и 11 после переустановки</h3>

<p align="center">
  На русском языке, с открытым исходным кодом. Без аккаунтов, рекламы, телеметрии и выдуманных оценок «здоровья ПК».
</p>

<p align="center">
  <a href="https://github.com/Lowomeister/Merno/releases/latest"><strong>⬇ Скачать Merno-Setup.exe</strong></a>
  &nbsp;·&nbsp;
  <a href="#что-умеет">Что умеет</a>
  &nbsp;·&nbsp;
  <a href="#как-начать">Как начать</a>
  &nbsp;·&nbsp;
  <a href="#безопасность">Безопасность</a>
  &nbsp;·&nbsp;
  <a href="#частые-вопросы">FAQ</a>
</p>

---

<p align="center">
  <strong>Всё под контролем</strong> · предпросмотр до изменений и откат
  &nbsp;&nbsp;|&nbsp;&nbsp;
  <strong>Честный подход</strong> · без активаторов, обхода TTL и Яндекса
  &nbsp;&nbsp;|&nbsp;&nbsp;
  <strong>Открытый код</strong> · GPL-3.0, сборка из исходников
</p>

## Интерфейс

<table>
  <tr>
    <td width="50%">
      <img src="docs/images/screenshot-home.png" alt="Merno: раздел Обзор">
      <br><sub><b>Обзор</b>: состояние ПК, быстрые действия и обновления программ</sub>
    </td>
    <td width="50%">
      <img src="docs/images/screenshot-apps.png" alt="Merno: раздел Программы">
      <br><sub><b>Программы</b>: каталог с иконками, пакетная установка и обновления</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/images/screenshot-clean.png" alt="Merno: раздел Диск">
      <br><sub><b>Диск</b>: шкала занятого места, очистка по категориям и тяжёлые папки</sub>
    </td>
    <td width="50%">
      <img src="docs/images/screenshot-tweaks.png" alt="Merno: раздел Настройки Windows">
      <br><sub><b>Система → Настройки Windows</b>: предпросмотр «До / После», уровни риска и откат</sub>
    </td>
  </tr>
</table>

## Что умеет

Пять вкладок сверху, поиск по всему приложению по `Ctrl+K` или `Ctrl+F`, переходы назад и вперёд по `Alt+←` / `Alt+→`.

| Раздел | Возможности |
|---|---|
| **Обзор** | Проверка компьютера, диагностика «Почему тормозит» (только чтение), пошаговый **Мастер настройки** из 4 этапов, предпросмотр «Что изменится» и **Мой компьютер** (характеристики, температуры, частота мониторов с автооткатом) |
| **Программы** | Установка из каталога и через `winget`, страница обновлений со счётчиком, удаление (обычное и принудительное), приложения Windows, **Компоненты и DLL** (VC++, DirectX, .NET, Java) |
| **Диск** | Очистка по категориям с оценкой объёма, кэш браузеров и программ (без паролей и вкладок), TRIM / дефрагментация, очистка WinSxS (DISM) и анализатор тяжёлых папок |
| **Система** | Автозагрузка, драйверы (NVIDIA, AMD, звук, периферия и удаление `oemNN.inf`), обновления Windows (установка, скрытие, удаление KB). В расширенном режиме: 58 настроек Windows и визуальный предпросмотр контекстного меню |
| **Инструменты** | Быстрое обслуживание (починка Windows, сброс сети, точка восстановления, DNS, перезапуск Проводника), таймер выключения, плитки быстрого доступа, **Откат изменений** и **Журнал** |

**Два режима оптимизации:** **Обычный** (по умолчанию: меньше диагностики, рекламных блоков и лишних фоновых служб) и **Игровой** (то же самое плюс параметры для игр и питания). Состав всегда виден заранее в «Что изменится».

**Оформление:** 9 тёмных тем (включая Новогоднюю со снегопадом), 3 значка на выбор, масштаб интерфейса, плавная прокрутка, перенос настроек в файл, ограничение скорости скачивания и работа в трее.

## Как начать

1. **[Скачайте `Merno-Setup.exe`](https://github.com/Lowomeister/Merno/releases/latest)** с GitHub Releases и запустите установщик.
2. **Выберите папку** (по умолчанию `Program Files\Merno`) и запустите Merno. Программа запросит права администратора (UAC) один раз при запуске.
3. Нажмите **«Проверить»**, **«Почему тормозит»** или пройдите **«Мастер настройки»**. Ничего не меняется до вашего подтверждения.

> **Требования:** Windows 10 или 11 (64-разрядная) и интернет для загрузок. Для `winget` нужна Windows 10 1809+. .NET уже включён в установщик. Портативной сборки нет.

> **Предупреждение SmartScreen:** выпуски не подписаны Authenticode, поэтому Windows может предупредить при первом запуске. Скачивайте файл только со страницы выпусков.

<details>
<summary><b>Как проверить целостность файла по SHA-256</b></summary>

<br>

В PowerShell:

```powershell
Get-FileHash .\Merno-Setup.exe -Algorithm SHA256
```

Сравните полученный хеш с полем `setup_sha256` в `version.json` на странице выпуска. Встроенное автообновление дополнительно проверяет RSA-подпись разработчика.

</details>

## Безопасность

Основное окно Merno работает от администратора, чтобы менять настройки системы, драйверы и обновления. Всё, что касается недоверенных пользовательских файлов и ссылок, изолировано от повышенного процесса.

```mermaid
flowchart LR
    L["Merno.exe · нативный запускатель"] --> A["Окно Merno<br/>от администратора (UAC)"]
    A --> D["C:\ProgramData\Merno<br/>защищённый ACL"]
    A --> S["Реестр, службы, очистка,<br/>winget, драйверы, обновления"]
    A -- "--helper<br/>без прав админа" --> H["Разбор иконок, описаний<br/>и MUIVerb из HKCU"]
    A -- "токен Проводника" --> U["Ссылки, папки, удаляторы HKCU,<br/>отчёты на рабочий стол"]
    G["GitHub Releases"] -- "RSA-подпись + SHA-256" --> A
```

- **Нет скрытых изменений:** перед оптимизацией виден точный список, риск и объём.
- **Нет отключения обновлений Windows**, активаторов, телеметрии и сторонних установщиков в каталоге.
- **Откат:** прежние значения сохраняются до изменений и доступны в **Инструменты → Откат изменений**. Подробнее о модели защиты и ограничениях: [SECURITY.md](SECURITY.md).

<details>
<summary><b>Что уходит в сеть</b></summary>

<br>

Merno не собирает телеметрию и не требует аккаунта. В сеть уходят только запросы, нужные для работы выбранных разделов:

| Куда | Когда | Что видит сервис |
|---|---|---|
| GitHub Releases | проверка обновлений при запуске (отключается в настройках) | IP и номер версии Merno |
| GitHub (`raw.githubusercontent.com`) | открытие или обновление каталога драйверов | IP |
| NVIDIA | страница «Драйверы» на ПК с видеокартой NVIDIA | IP |
| Центр обновления Windows | открытие страницы «Обновления Windows» | запрос к Windows Update |
| GitHub (`microsoft/winget-cli`) | только если на ПК нет `winget` | IP |
| `winget` и сайты поставщиков | установка и обновление программ/драйверов по вашему клику | IP и запрошенный файл |
| Список LoaderSpot | установка Spotify (запуск только с подписью Spotify) | IP |
| Microsoft Store и сервис значков Google | загрузка иконок программ | IP и название/адрес сайта |
| Telegram и GitHub | только при нажатии кнопок в «Связаться с нами» | то, что вы отправили |

Отчёт о сбое сохраняется локально в `C:\ProgramData\Merno` и никуда не отправляется без вашего действия.

</details>

<details>
<summary><b>Что можно вернуть, а что нельзя</b></summary>

<br>

- **Можно вернуть:** сохранённые настройки Windows, службы, автозагрузку из реестра и Microsoft Store, состояние приложений Store, лимит скорости скачивания. Контекстное меню возвращается в **Система → Контекстное меню**.
- **Нельзя вернуть:** удалённые приложения, очищенные файлы и ярлыки, удалённые из папки автозагрузки.
- Перед важными действиями (удаление драйвера, принудительное удаление программы) Merno предлагает создать точку восстановления.

</details>

<details>
<summary><b>Для разработчиков: сборка и структура проекта</b></summary>

<br>

**Нужно:** Windows x64, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (версия закреплена в `global.json`), Python 3.9+, [Inno Setup 7](https://jrsoftware.org/isinfo.php) и интернет (`build.ps1` скачивает Zig 0.15.2 в `obj` с проверкой хеша).

```powershell
build.bat                                 # сборка: dist\Merno-Setup.exe и dist\Merno-Setup.zip
check.bat                                 # проверки версий, JSON-каталогов, сборка и тесты
dotnet test Merno.Tests\Merno.Tests.csproj # только тесты (не меняют настройки Windows)
```

Снимки интерфейса без изменения Windows: `Merno.exe --shot <папка> PageHome,PageTweaks`.

| Папка / файл | Назначение |
|---|---|
| `Core/` | логика: настройки, очистка, `winget`, драйверы, обновления, откат, безопасность путей и прав |
| `MainWindow.xaml`, `MainWindow/` | интерфейс и разделы |
| `UI/`, `PageShell.cs`, `FlowColumns.cs` | помощники интерфейса и общая раскладка страниц |
| `Themes/Dark.xaml` | палитра и стили всех тёмных тем |
| `Assets/` | каталоги `apps.json`, `drivers.json`, значки, шрифты, «Что нового» |
| `Merno.Tests/` | автотесты логики и безопасности (xUnit) |
| `tools/` | установщик Inno Setup, нативный запускатель, сборка и выпуск |
| `docs/` | изображения для README и лицензии сторонних компонентов |

</details>

## Частые вопросы

<details>
<summary><b>Merno бесплатная?</b></summary>

Да. Открытый код под GPL-3.0-or-later, без платных версий, подписок и рекламы.
</details>

<details>
<summary><b>Есть ли портативная версия?</b></summary>

Нет. Установленная копия проходит через нативный запускатель, который проверяет права папки установки и очищает окружение до загрузки .NET.
</details>

<details>
<summary><b>Можно ли выбрать другую папку при установке?</b></summary>

Да, любую локальную папку, кроме корня диска, системных папок и ссылок. На неё выставляются защитные права, а путь запоминается для обновлений и автозапуска.
</details>

<details>
<summary><b>Почему окно не закрывается крестиком?</b></summary>

Крестик сворачивает Merno в трей рядом с часами. Чтобы выйти полностью, нажмите правой кнопкой по значку в трее и выберите «Выход».
</details>

<details>
<summary><b>Поддерживаются ли Windows 7, 8 или 32-битные системы?</b></summary>

Нет, только 64-разрядные Windows 10 и 11.
</details>

## Поддержка и участие

Нашли ошибку или есть идея? Напишите в [GitHub Issues](https://github.com/Lowomeister/Merno/issues/new/choose) или в Telegram-бот [@Lowomebot](https://t.me/Lowomebot?start=merno). Об уязвимостях сообщайте по [SECURITY.md](SECURITY.md).

**Участники:** [Lowomeister](https://github.com/Lowomeister) (разработчик) · [Rub1nchik](https://github.com/Rub1nchik702) (компаньон) · [Antigravity](https://antigravity.google) (Google DeepMind, ИИ-помощник)

## Лицензия

Copyright © 2026 Merno contributors. Распространяется по [GPL-3.0-or-later](LICENSE.txt) без каких-либо гарантий.

<details>
<summary><b>English license notice и права на название</b></summary>

<br>

> Merno is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. Merno is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.

Название «Merno» и значок Merno в лицензию не входят: форки нельзя называть Merno и выдавать за оригинал. Неизменённые выпуски можно распространять как есть со ссылкой на этот репозиторий.

Сторонние компоненты и шрифты: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

</details>
