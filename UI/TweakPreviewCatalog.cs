// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.UI;

/// <summary>Тип интерактивной векторной мини-сцены Windows для предпросмотра настройки.</summary>
public enum TweakPreviewSceneKind
{
    Taskbar,
    Explorer,
    WindowVisual,
    DesktopAndStart,
    InputAndGaming,
    PowerAndDisk,
    Services,
    PrivacyAndNetwork,
    Updates,
    Security
}

/// <summary>Метаданные предпросмотра «До → После» для одной настройки Windows.</summary>
public sealed record TweakPreviewSpec(
    string TweakId,
    TweakPreviewSceneKind SceneKind,
    string SceneTitle,
    string SceneGlyph,
    string BeforeLabel,
    string AfterLabel,
    string SummaryDiff);

/// <summary>Каталог предпросмотров для всех настроек из <see cref="Core.Catalog"/> (чистый C#, без WPF).</summary>
public static class TweakPreviewCatalog
{
    private static readonly Dictionary<string, TweakPreviewSpec> Specs = BuildSpecs();

    private static Dictionary<string, TweakPreviewSpec> BuildSpecs()
    {
        var list = new TweakPreviewSpec[]
        {
            // ================= ПРОИЗВОДИТЕЛЬНОСТЬ =================
            new("power_high", TweakPreviewSceneKind.PowerAndDisk, "Питание · Частота процессора", "\uE945",
                "Сбалансированная схема, частота снижается в простое",
                "Высокая производительность, стабильная максимальная частота",
                "Сбалансированная частота → максимум без просадок"),
            new("usb_pcie_power", TweakPreviewSceneKind.PowerAndDisk, "Питание · USB и PCI Express", "\uE945",
                "USB и PCIe уходят в режим энергосбережения",
                "Порты USB и видеокарта всегда активны без задержек пробуждения",
                "Экономия питания устройств → постоянная готовность USB и PCIe"),
            new("power_throttling", TweakPreviewSceneKind.PowerAndDisk, "Питание · Фоновые процессы", "\uE964",
                "Windows замедляет фоновые программы ради экономии энергии",
                "Фоновые задачи работают на полной скорости процессора",
                "Ограничение фона → полная частота для фоновых программ"),
            new("hibernate_off", TweakPreviewSceneKind.PowerAndDisk, "Диск C: · Гибернация", "\uEDA2",
                "Файл hiberfil.sys занимает несколько ГБ на системном диске",
                "Файл hiberfil.sys удалён, место на диске C: свободно",
                "Гибернация и hiberfil.sys → свободные ГБ на диске C:"),
            new("mmcss", TweakPreviewSceneKind.InputAndGaming, "Планировщик · Игры и мультимедиа", "\uE7FC",
                "Игры делят процессор с фоновыми задачами на общих условиях",
                "Планировщик MMCSS отдаёт играм высокий приоритет обработки",
                "Обычный приоритет → высокий приоритет игр и мультимедиа"),
            new("ntfs_lastaccess", TweakPreviewSceneKind.PowerAndDisk, "Диск SSD · Файловая система NTFS", "\uEDA2",
                "При каждом открытии файла NTFS дописывает время доступа",
                "Чтение файлов проходит без лишней записи времени доступа",
                "Запись даты при чтении → чтение без лишних обращений к диску"),
            new("sysmain", TweakPreviewSceneKind.Services, "Службы Windows · SysMain", "\uE713",
                "SysMain запускается автоматически и постоянно держит кэш",
                "SysMain переведена на запуск «Вручную» — только при запросе",
                "SysMain: Авто → Вручную"),
            new("search_index", TweakPreviewSceneKind.Services, "Службы Windows · Поиск (WSearch)", "\uE721",
                "WSearch постоянно индексирует файлы на диске в фоне",
                "Служба WSearch отключена, фоновая индексация не грузит диск",
                "WSearch: Авто → Отключена"),
            new("vbs_off", TweakPreviewSceneKind.Security, "Безопасность · Целостность памяти", "\uE83D",
                "Изоляция ядра и VBS активны и проверяют код драйверов",
                "Целостность памяти выключена — выше риск, ниже защита ядра",
                "Целостность памяти вкл. → выкл. (снижает защиту)"),

            // ================= ИГРЫ =================
            new("gamedvr_off", TweakPreviewSceneKind.InputAndGaming, "Игры · Фоновая запись (GameDVR)", "\uE7FC",
                "Windows постоянно пишет клипы экрана в фоне во время игры",
                "Фоновая запись отключена, ресурсы видеокарты не тратятся",
                "Фоновая запись ● REC → запись выключена"),
            new("gamemode", TweakPreviewSceneKind.InputAndGaming, "Игры · Игровой режим Windows", "\uE7FC",
                "Фоновые обновления и задачи конкурируют с запущенной игрой",
                "Игровой режим приостанавливает фон и фокусирует ресурсы на игре",
                "Обычный режим → приоритет кадрам и ресурсам игры"),
            new("hags", TweakPreviewSceneKind.InputAndGaming, "Графика · Планирование GPU (HAGS)", "\uE7FC",
                "Очередь кадров видеокарты управляется процессором",
                "Видеокарта сама планирует память и кадры напрямую",
                "Планирование на CPU → аппаратное планирование на GPU"),
            new("windowed_opt", TweakPreviewSceneKind.InputAndGaming, "Графика · Оконный режим DirectX", "\uE7FC",
                "Старые игры DirectX 10/11 в окне проходят через лишний буфер",
                "Прямой вывод SwapEffect уменьшает задержку в окне и без рамки",
                "Буферизация окна → оптимизированный вывод DX10/11"),
            new("mouse_accel", TweakPreviewSceneKind.InputAndGaming, "Ввод · Ускорение мыши", "\uE7FC",
                "Дистанция курсора зависит от резкости движения руки (кривая)",
                "Линейное перемещение 1:1 — курсор точно повторяет движение руки",
                "Нелинейное ускорение → точное линейное движение 1:1"),
            new("sticky_keys", TweakPreviewSceneKind.InputAndGaming, "Клавиатура · Залипание клавиш", "\uE765",
                "Пять быстрых нажатий Shift сворачивают игру окном залипания",
                "Горячая клавиша 5× Shift отключена, окно не прерывает игру",
                "5× Shift открывает окно → 5× Shift не мешает"),

            // ================= КОНФИДЕНЦИАЛЬНОСТЬ =================
            new("telemetry", TweakPreviewSceneKind.PrivacyAndNetwork, "Сеть · Телеметрия Windows", "\uE774",
                "Служба DiagTrack и планировщик отправляют диагностику в облако",
                "Отправка сведена к минимуму, службы и задачи сбора выключены",
                "Поток телеметрии в облако → минимальная отправка"),
            new("ads", TweakPreviewSceneKind.DesktopAndStart, "Пуск и экран · Рекомендации", "\uE80F",
                "В Пуске и Проводнике показываются рекламные карточки и советы",
                "Чистое меню Пуск без рекламных плиток и навязчивых советов",
                "Рекламные блоки и советы → чистый интерфейс"),
            new("bing", TweakPreviewSceneKind.DesktopAndStart, "Поиск Windows · Результаты Bing", "\uE721",
                "В поиске рядом с локальными файлами открывается веб-колонка Bing",
                "Поиск показывает только программы и файлы на вашем компьютере",
                "Файлы + веб-поиск Bing → только локальный поиск"),
            new("activity", TweakPreviewSceneKind.PrivacyAndNetwork, "Сеть · Журнал действий", "\uE753",
                "История открытых окон и приложений синхронизируется с облаком",
                "Публикация и отправка журнала действий остановлены",
                "Синхронизация действий в облако → журнал не отправляется"),
            new("copilot", TweakPreviewSceneKind.Taskbar, "Панель задач · Copilot и Recall", "\uE7F4",
                "На панели задач видна кнопка Copilot и активен анализ Recall",
                "Встроенный Copilot и снимки экрана Recall отключены",
                "Кнопка Copilot и Recall → скрыты и выключены"),
            new("delivery_opt", TweakPreviewSceneKind.PrivacyAndNetwork, "Сеть · Оптимизация доставки", "\uE774",
                "Компьютер раздаёт скачанные обновления другим ПК в сети",
                "Обновления идут только от Microsoft без раздачи другим узлам",
                "P2P-раздача другим ПК → загрузка только с Microsoft"),

            // ================= WINDOWS AI =================
            new("ai_recall_off", TweakPreviewSceneKind.PrivacyAndNetwork, "Windows AI · Recall (Policies)", "\uE753",
                "Снимки экрана Recall и анализ истории могут быть включены на Copilot+ ПК",
                "Через политики Windows (Policies) запрещены снимки и включение Recall",
                "Recall доступен → запрещён через политики WindowsAI"),
            new("ai_click_to_do_off", TweakPreviewSceneKind.WindowVisual, "Windows AI · Click To Do (Policies)", "\uE737",
                "Контекстная ИИ-панель Click To Do может появляться поверх экрана",
                "Через политики Windows (Policies) функция Click To Do отключена",
                "Click To Do разрешён → отключён через политики WindowsAI"),
            new("ai_notepad_paint_off", TweakPreviewSceneKind.WindowVisual, "Windows AI · Блокнот и Paint (Policies)", "\uE790",
                "В Блокноте и Paint доступны встроенные ИИ-функции и генерация контента",
                "Через политики Windows (Policies) ИИ-функции Блокнота и Paint выключены",
                "ИИ в Блокноте и Paint → выключены через политики"),
            new("ai_agents_block_window", TweakPreviewSceneKind.Security, "Windows AI · Доступ агентов к окнам (Policies)", "\uE83D",
                "Встроенный ИИ-агент параметров и анализ данных Windows AI не ограничены политиками",
                "Через политики Windows (Policies) отключены Settings Agent и анализ данных Windows AI",
                "ИИ-агенты Windows не ограничены → ограничены через политики WindowsAI"),

            // ================= ИНТЕРФЕЙС =================
            new("classic_menu", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Контекстное меню", "\uE737",
                "Компактное меню Windows 11 прячет часть пунктов за лишним кликом",
                "Сразу открывается полное классическое меню как в Windows 10",
                "Сокращённое меню Win 11 → полное классическое меню"),
            new("menu_delay", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Скорость подменю", "\uE737",
                "Вложенные списки меню открываются с паузой 400 мс",
                "Задержка снижена до 100 мс — подменю раскрывается почти сразу",
                "Задержка 400 мс → быстрый отклик 100 мс"),
            new("visual_fx", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Анимации окон", "\uE737",
                "Окна и панель задач проигрывают плавные переходы сворачивания",
                "Окна сворачиваются и разворачиваются мгновенно без анимаций",
                "Длинные анимации окон → мгновенное переключение"),
            new("transparency", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Прозрачность", "\uE790",
                "Панели и меню рисуются с эффектом полупрозрачного стекла",
                "Сплошные непрозрачные поверхности без лишней нагрузки на GPU",
                "Полупрозрачное стекло → ровные сплошные панели"),
            new("end_task", TweakPreviewSceneKind.Taskbar, "Панель задач · Завершить задачу", "\uE7F4",
                "В правом клике по значку окна нет быстрого закрытия зависшей программы",
                "В меню значка появляется пункт «Завершить задачу» без Диспетчера",
                "Обычное меню значка → добавлен пункт «Завершить задачу»"),

            // ================= УДОБСТВО =================
            new("conv_start_left", TweakPreviewSceneKind.Taskbar, "Панель задач · Кнопка «Пуск»", "\uE7F4",
                "Кнопка «Пуск» и значки выровнены по центру панели задач",
                "Кнопка «Пуск» закреплена в левом углу, как в Windows 10",
                "Пуск по центру → Пуск слева"),
            new("conv_desktop_pc", TweakPreviewSceneKind.DesktopAndStart, "Рабочий стол · Этот компьютер", "\uE7F4",
                "На рабочем столе по умолчанию только Корзина",
                "Появляется классический значок «Этот компьютер» для быстрого доступа",
                "Только Корзина → добавлен значок «Этот компьютер»"),
            new("conv_dark_theme", TweakPreviewSceneKind.WindowVisual, "Оформление · Тема Windows", "\uE790",
                "Светлые окна Проводника и светлая панель задач",
                "Единая тёмная тема для системы и приложений Windows",
                "Светлое оформление → тёмная тема Windows"),
            new("conv_hide_search", TweakPreviewSceneKind.Taskbar, "Панель задач · Поле поиска", "\uE721",
                "Широкое поле поиска занимает место рядом с кнопкой «Пуск»",
                "Поле поиска скрыто — на панели задач больше места для окон",
                "Широкий поиск на панели → поиск скрыт"),
            new("conv_hide_taskview", TweakPreviewSceneKind.Taskbar, "Панель задач · Представление задач", "\uE7C4",
                "На панели задач видна кнопка переключения рабочих столов",
                "Кнопка скрыта с панели, но сочетание Win+Tab продолжает работать",
                "Кнопка на панели → скрыта (Win+Tab работает)"),

            // ================= ПРОВОДНИК =================
            new("file_ext", TweakPreviewSceneKind.Explorer, "Проводник · Расширения файлов", "\uE8B7",
                "Имена показываются без окончаний: «Договор», «Фото»",
                "Видно настоящие расширения: «Договор.pdf», «Установщик.exe»",
                "Скрытые окончания → видны .pdf, .exe, .zip"),
            new("this_pc", TweakPreviewSceneKind.Explorer, "Проводник · Стартовый экран", "\uE8B7",
                "Проводник открывается на «Главной» со списком недавних файлов",
                "Сразу открывается «Этот компьютер» с дисками C: и D:",
                "Старт на «Главной» → сразу «Этот компьютер»"),
            new("no_recent", TweakPreviewSceneKind.Explorer, "Проводник · Недавние файлы", "\uE8B7",
                "Проводник и Пуск запоминают и показывают недавно открытые файлы",
                "Список недавних файлов и частых папок не ведётся",
                "История недавних файлов → чистый список без истории"),
            new("checkboxes", TweakPreviewSceneKind.Explorer, "Проводник · Галочки выделения", "\uE8B7",
                "Для выбора нескольких файлов нужно зажимать Ctrl или тянуть рамку",
                "У каждого файла появляется удобная галочка для выделения мышью",
                "Выделение через Ctrl → галочки у файлов и папок"),
            new("hidden_files", TweakPreviewSceneKind.Explorer, "Проводник · Скрытые элементы", "\uE8B7",
                "Системные папки AppData и файлы вроде .env скрыты из списка",
                "Скрытые файлы и папки отображаются полупрозрачными в Проводнике",
                "Скрытые файлы не видны → показаны AppData и .env"),

            // ================= СЛУЖБЫ =================
            new("svc_misc", TweakPreviewSceneKind.Services, "Службы Windows · Редкие функции", "\uE713",
                "Службы карт, факса, отчётов и геолокации готовы к автозапуску",
                "Редкие службы переведены на «Вручную», а RetailDemo отключена",
                "Редкие службы: Авто → Вручную / Отключена"),
            new("remote_reg", TweakPreviewSceneKind.Services, "Службы Windows · RemoteRegistry", "\uE713",
                "Служба удалённого реестра может принимать сетевые запросы",
                "RemoteRegistry отключена — доступ к реестру по сети закрыт",
                "RemoteRegistry: Вручную → Отключена"),
            new("print_off", TweakPreviewSceneKind.Services, "Службы Windows · Диспетчер печати", "\uE749",
                "Служба Spooler запущена в фоне для принтеров и печати в PDF",
                "Служба Spooler отключена — подходит, если печать не нужна",
                "Spooler: Авто → Отключена (без печати и PDF)"),

            // ================= ОБНОВЛЕНИЯ =================
            new("no_auto_reboot", TweakPreviewSceneKind.Updates, "Центр обновления · Перезагрузка", "\uE777",
                "После плановой установки обновлений Windows может сама перезагрузить ПК",
                "Пока вы работаете в системе, автоматическая перезагрузка запрещена",
                "Внезапная перезагрузка → перезагрузка только по вашей команде"),
            new("no_driver_wu", TweakPreviewSceneKind.Updates, "Центр обновления · Драйверы", "\uE777",
                "Центр обновления может заменить ваши драйверы на версии из каталога",
                "Обновления Windows не трогают драйверы устройств — вы ставите их сами",
                "Автозамена драйверов → обновления без драйверов"),
            new("defer_feature", TweakPreviewSceneKind.Updates, "Центр обновления · Отсрочка", "\uE777",
                "Крупные обновления функций приходят сразу после выхода",
                "Крупные обновления отложены на 365 дней, патчи безопасности приходят сразу",
                "Крупные релизы сразу → отсрочка +365 дн., безопасность ✓"),
            new("defer_quality_4d", TweakPreviewSceneKind.Updates, "Центр обновления · Отсрочка качества (Policies)", "\uE777",
                "Обновления безопасности и качества ставятся сразу после публикации",
                "Через политики Windows (Policies) обновления качества и безопасности отложены на 4 дня без отключения службы",
                "Патчи сразу → отсрочка на 4 дня через политики"),

            // ================= ЗАЩИТА WINDOWS =================
            new("wpbt_block", TweakPreviewSceneKind.Security, "Загрузка · Таблица WPBT (UEFI)", "\uE83D",
                "Windows при старте может запускать бинарный файл из прошивки UEFI (WPBT)",
                "Запуск WPBT запрещён параметром DisableWpbtExecution=1 после перезагрузки",
                "Выполнение WPBT разрешено → заблокировано при старте"),
            new("defender_off", TweakPreviewSceneKind.Security, "Безопасность · Защитник Windows", "\uE83D",
                "Защита в реальном времени проверяет файлы, загрузки и процессы",
                "Защитник Windows выключен — нужен сторонний антивирус",
                "Защитник активен → выключен (высокий риск)"),
            new("uac_quiet", TweakPreviewSceneKind.Security, "Безопасность · Контроль учётных записей", "\uE83D",
                "Перед правами администратора Windows показывает окно подтверждения UAC",
                "Запрос UAC не появляется — любая программа получает права молча",
                "Окно подтверждения UAC → запуск без запроса (риск)"),
            new("smartscreen_off", TweakPreviewSceneKind.Security, "Безопасность · Фильтр SmartScreen", "\uE83D",
                "SmartScreen предупреждает о незнакомых файлах и опасных сайтах Edge",
                "Предупреждения SmartScreen отключены — файлы запускаются без проверки",
                "Проверка SmartScreen → предупреждения выключены (риск)"),
            new("edge_remove", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Microsoft Edge", "\uE71D",
                "В системе установлен Microsoft Edge и его ярлыки на рабочем столе",
                "Microsoft Edge удалён, остаётся ваш основной браузер",
                "Edge установлен → Edge удалён (остаётся другой браузер)"),

            // ================= ПРИЛОЖЕНИЯ =================
            new("debloat", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Очистка от лишнего", "\uE71D",
                "Предустановлены Новости, Погода, Карты, Пасьянсы, Clipchamp и промо",
                "Лишние приложения удалены; Калькулятор, Блокнот, Фото и Store на месте",
                "Предустановленный мусор → только нужные базовые приложения"),
            new("widgets", TweakPreviewSceneKind.Taskbar, "Панель задач · Виджеты Windows", "\uE7F4",
                "В левом углу панели задач показывается лента погоды и новостей",
                "Пакет виджетов удалён, кнопка и фоновая лента новостей убраны",
                "Кнопка погоды и новостей → виджеты удалены"),
            new("xbox_bar", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Xbox Game Bar", "\uE7FC",
                "При нажатии Win+G поверх игр открывается оверлей Xbox Game Bar",
                "Оверлей Xbox Game Bar удалён; сам Xbox и Game Pass остаются",
                "Оверлей Win+G → удалён (Xbox и Game Pass остаются)"),
            new("onedrive", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Microsoft OneDrive", "\uE753",
                "OneDrive работает в трее и синхронизирует папки с облаком",
                "OneDrive удалён из системы и автозапуска",
                "Синхронизация OneDrive → приложение удалено")
        };

        var map = new Dictionary<string, TweakPreviewSpec>(list.Length, StringComparer.Ordinal);
        foreach (var spec in list)
            map.Add(spec.TweakId, spec);
        return map;
    }

    /// <summary>Возвращает описание предпросмотра по ID настройки.</summary>
    public static TweakPreviewSpec Get(string tweakId)
    {
        if (!string.IsNullOrEmpty(tweakId) && Specs.TryGetValue(tweakId, out var spec))
            return spec;

        return new TweakPreviewSpec(
            TweakId: tweakId ?? string.Empty,
            SceneKind: TweakPreviewSceneKind.WindowVisual,
            SceneTitle: "Настройка Windows",
            SceneGlyph: "\uE713",
            BeforeLabel: "Исходное состояние Windows",
            AfterLabel: "Состояние после применения настройки",
            SummaryDiff: "До изменения → После изменения");
    }

    /// <summary>Проверяет, есть ли явная спецификация предпросмотра для указанного ID.</summary>
    public static bool TryGet(string tweakId, out TweakPreviewSpec? spec)
    {
        if (string.IsNullOrEmpty(tweakId))
        {
            spec = null;
            return false;
        }
        return Specs.TryGetValue(tweakId, out spec);
    }

    /// <summary>Все идентификаторы настроек, описанные в каталоге предпросмотров.</summary>
    public static IReadOnlyCollection<string> AllIds() => Specs.Keys;
}
