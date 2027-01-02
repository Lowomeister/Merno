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
            new("power_high", TweakPreviewSceneKind.PowerAndDisk, "Питание · Схема производительности", "\uE945",
                "Сбалансированная схема питания",
                "Схема «Высокая производительность» (выше расход и нагрев)",
                "Сбалансированная → Высокая производительность"),
            new("usb_pcie_power", TweakPreviewSceneKind.PowerAndDisk, "Питание · USB и PCI Express", "\uE945",
                "Энергосбережение USB и PCI Express включено",
                "Энергосбережение USB и PCI Express отключено",
                "Экономия питания USB и PCIe → отключена"),
            new("power_throttling", TweakPreviewSceneKind.PowerAndDisk, "Питание · Фоновые программы", "\uE964",
                "Windows ограничивает скорость фоновых задач для экономии энергии",
                "Ограничение скорости фоновых программ отключено",
                "Ограничение фона → отключено"),
            new("hibernate_off", TweakPreviewSceneKind.PowerAndDisk, "Системный диск · Гибернация", "\uEDA2",
                "Гибернация и быстрый запуск включены (файл hiberfil.sys)",
                "Гибернация отключена, место на системном диске может освободиться",
                "Гибернация вкл. → выкл. (спящий режим остаётся)"),
            new("mmcss", TweakPreviewSceneKind.InputAndGaming, "Планировщик · Игры и мультимедиа", "\uE7FC",
                "Стандартное распределение времени процессора",
                "Повышенный приоритет для поддерживающих его игр и программ",
                "Обычный приоритет → высокий (прирост FPS не гарантируется)"),
            new("ntfs_lastaccess", TweakPreviewSceneKind.PowerAndDisk, "Системный диск · Файловая система NTFS", "\uEDA2",
                "При открытии файла NTFS обновляет дату последнего доступа",
                "Дата последнего доступа при открытии файлов не обновляется",
                "Обновление даты доступа → отключено (ускорение не гарантируется)"),
            new("sysmain", TweakPreviewSceneKind.Services, "Службы Windows · SysMain", "\uE713",
                "Служба SysMain запускается автоматически",
                "Служба SysMain переведена на запуск «Вручную»",
                "SysMain: Авто → Вручную"),
            new("search_index", TweakPreviewSceneKind.Services, "Службы Windows · Поиск (WSearch)", "\uE721",
                "Служба индексации WSearch запущена автоматически",
                "Служба WSearch отключена, поиск станет медленнее",
                "WSearch: Авто → Отключена"),
            new("vbs_off", TweakPreviewSceneKind.Security, "Безопасность · «Целостность памяти»", "\uE83D",
                "Изоляция ядра и «Целостность памяти» включены",
                "«Целостность памяти» выключена: снижается защита и риск для античитов",
                "Целостность памяти вкл. → выкл. (высокий риск)"),

            // ================= ИГРЫ =================
            new("gamedvr_off", TweakPreviewSceneKind.InputAndGaming, "Игры · Фоновая запись (GameDVR)", "\uE7FC",
                "Фоновая запись игр и клипов Xbox Game Bar включена",
                "Фоновая запись и снимки через Xbox Game Bar отключены",
                "Фоновая запись вкл. → выкл."),
            new("gamemode", TweakPreviewSceneKind.InputAndGaming, "Игры · Игровой режим Windows", "\uE7FC",
                "Обычный режим работы без игрового приоритета",
                "Игровой режим включён: меньше вмешательства фоновых задач",
                "Игровой режим выкл. → вкл."),
            new("hags", TweakPreviewSceneKind.InputAndGaming, "Графика · Планирование GPU (HAGS)", "\uE7FC",
                "Стандартное планирование работы видеокарты",
                "Аппаратное планирование видеокарты (если поддерживается)",
                "Планирование GPU: стандартное → аппаратное"),
            new("windowed_opt", TweakPreviewSceneKind.InputAndGaming, "Графика · Оконный режим DirectX", "\uE7FC",
                "Обычный вывод игр DirectX 10/11 в окне и без рамки",
                "Включена оптимизация SwapEffect для оконного режима",
                "Обычный вывод DX10/11 → оптимизация в окне"),
            // ================= ВВОД =================
            new("mouse_accel", TweakPreviewSceneKind.InputAndGaming, "Ввод · Ускорение курсора", "\uE7FC",
                "Ускорение курсора включено: скорость зависит от резкости движения",
                "Ускорение отключено: движение курсора точнее повторяет мышь (после повторного входа)",
                "Ускорение курсора вкл. → выкл."),
            new("mouse_speed_default", TweakPreviewSceneKind.InputAndGaming, "Ввод · Скорость курсора", "\uE962",
                "Пользовательская или смещённая скорость указателя",
                "Стандартная средняя скорость (10 из 20, 6-е деление, после повторного входа)",
                "Скорость курсора → средняя (10 из 20)"),
            new("mouse_no_snap", TweakPreviewSceneKind.InputAndGaming, "Ввод · Перевод на кнопку по умолчанию", "\uE962",
                "В новых окнах курсор сам прыгает на кнопку по умолчанию",
                "Курсор остаётся на месте при открытии диалогов (после повторного входа)",
                "Прыжок курсора на кнопку → отключён"),
            new("sticky_keys", TweakPreviewSceneKind.InputAndGaming, "Клавиатура · Сочетания спецвозможностей", "\uE765",
                "Клавиши запускают залипание, фильтрацию и озвучивание",
                "Вызов этих режимов клавишами отключён (доступ в «Параметрах» остаётся)",
                "Вызов спецвозможностей клавишами вкл. → выкл."),

            // ================= КОНФИДЕНЦИАЛЬНОСТЬ =================
            new("telemetry", TweakPreviewSceneKind.PrivacyAndNetwork, "Сеть · Диагностические данные", "\uE774",
                "Стандартный уровень диагностических данных, службы активны",
                "Минимум для твоей редакции; связанные службы и задачи отключены",
                "Диагностика → минимум для твоей редакции"),
            new("ads", TweakPreviewSceneKind.DesktopAndStart, "Пуск и экран · Рекомендации", "\uE80F",
                "Показываются предложения в «Пуске», на блокировке и в Проводнике",
                "Часть рекламных и рекомендательных блоков отключена",
                "Рекламные блоки → отключены (зависит от версии)"),
            new("bing", TweakPreviewSceneKind.DesktopAndStart, "Поиск Windows · Веб-результаты", "\uE721",
                "Поиск в меню «Пуск» показывает файлы и результаты из интернета",
                "Поиск показывает только локальные файлы и программы",
                "Файлы и веб-поиск → только локальный поиск"),
            new("activity", TweakPreviewSceneKind.PrivacyAndNetwork, "Сеть · Журнал действий", "\uE753",
                "Ведётся и синхронизируется журнал действий Windows",
                "Публикация и синхронизация журнала действий ограничены",
                "Журнал действий → ограничен"),
            new("copilot", TweakPreviewSceneKind.Taskbar, "Политики · Copilot и Recall", "\uE7F4",
                "Политики встроенного Copilot и снимков Recall не заданы",
                "Встроенная панель Copilot и снимки Recall отключены политикой",
                "Встроенный Copilot и Recall → отключены (если есть)"),
            new("delivery_opt", TweakPreviewSceneKind.PrivacyAndNetwork, "Сеть · Оптимизация доставки", "\uE774",
                "Компьютер может раздавать скачанные обновления другим ПК в сети",
                "Загрузка обновлений только с серверов Microsoft без раздачи",
                "Раздача обновлений другим ПК → отключена"),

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
                "Встроенный ИИ-агент параметров Windows AI не ограничен политикой",
                "Через политику Windows (Policies) отключён Settings Agent (DisableSettingsAgent)",
                "ИИ-агент Windows не ограничен → отключён через политику WindowsAI"),

            // ================= ИНТЕРФЕЙС =================
            new("classic_menu", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Контекстное меню", "\uE737",
                "Сокращённое меню Windows 11 с пунктом «Показать дополнительные параметры»",
                "Полное классическое меню как в Windows 10 (после перезагрузки)",
                "Меню Windows 11 → классическое меню"),
            new("menu_delay", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Задержка подменю", "\uE737",
                "Вложенные меню открываются с задержкой 400 мс",
                "Задержка появления вложенных меню снижена до 100 мс",
                "Задержка подменю: 400 мс → 100 мс"),
            new("visual_fx", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Анимации окон", "\uE737",
                "Включены анимации сворачивания окон и панели задач",
                "Анимации сворачивания окон и панели задач отключены",
                "Анимации окон и панели задач вкл. → выкл."),
            new("transparency", TweakPreviewSceneKind.WindowVisual, "Интерфейс · Прозрачность", "\uE790",
                "Панели и меню отображаются с эффектом прозрачности",
                "Эффект прозрачности отключён",
                "Прозрачность вкл. → выкл."),
            new("end_task", TweakPreviewSceneKind.Taskbar, "Панель задач · Завершить задачу", "\uE7F4",
                "В меню значка на панели задач нет команды «Завершить задачу»",
                "Добавлен пункт «Завершить задачу» в меню значка на панели задач",
                "Меню значка → добавлен «Завершить задачу»"),

            // ================= УДОБСТВО =================
            new("conv_start_left", TweakPreviewSceneKind.Taskbar, "Панель задач · Кнопка «Пуск»", "\uE7F4",
                "Кнопка «Пуск» и значки выровнены по центру панели задач",
                "Кнопка «Пуск» выровнена по левому краю, как в Windows 10",
                "Пуск по центру → Пуск слева"),
            new("conv_desktop_pc", TweakPreviewSceneKind.DesktopAndStart, "Рабочий стол · Этот компьютер", "\uE7F4",
                "Значок «Этот компьютер» скрыт на рабочем столе",
                "На рабочем столе показан значок «Этот компьютер»",
                "Значок «Этот компьютер» скрыт → показан"),
            new("conv_dark_theme", TweakPreviewSceneKind.WindowVisual, "Оформление · Тема Windows", "\uE790",
                "Светлая тема для окон и панели задач Windows",
                "Тёмная тема для системы и приложений Windows",
                "Светлая тема → тёмная тема Windows"),
            new("conv_hide_search", TweakPreviewSceneKind.Taskbar, "Панель задач · Поле поиска", "\uE721",
                "Поле поиска показано рядом с кнопкой «Пуск»",
                "Поле поиска скрыто (искать можно через меню «Пуск»)",
                "Поиск на панели → скрыт"),
            new("conv_hide_taskview", TweakPreviewSceneKind.Taskbar, "Панель задач · Представление задач", "\uE7C4",
                "Кнопка «Представление задач» показана на панели задач",
                "Кнопка скрыта; сочетание Win+Tab продолжает работать",
                "Кнопка на панели → скрыта (Win+Tab работает)"),

            // ================= ПРОВОДНИК =================
            new("file_ext", TweakPreviewSceneKind.Explorer, "Проводник · Расширения файлов", "\uE8B7",
                "Имена показываются без расширений: «Договор», «Фото»",
                "Видны расширения файлов: «Договор.pdf», «Установщик.exe»",
                "Скрытые расширения → видны .pdf, .exe, .zip"),
            new("this_pc", TweakPreviewSceneKind.Explorer, "Проводник · Стартовый экран", "\uE8B7",
                "Проводник открывается на «Главной» со списком недавних файлов",
                "Сразу открывается раздел «Этот компьютер» с дисками",
                "Старт на «Главной» → сразу «Этот компьютер»"),
            new("no_recent", TweakPreviewSceneKind.Explorer, "Проводник · Недавние файлы", "\uE8B7",
                "Проводник и меню «Пуск» показывают недавно открытые файлы",
                "Отображение недавних файлов и частых папок отключено",
                "Недавние файлы → скрыты"),
            new("checkboxes", TweakPreviewSceneKind.Explorer, "Проводник · Галочки выделения", "\uE8B7",
                "Выбор нескольких файлов через Ctrl или выделение рамкой",
                "У файлов и папок появляются галочки для выделения мышью",
                "Без галочек → галочки у файлов и папок"),
            new("hidden_files", TweakPreviewSceneKind.Explorer, "Проводник · Скрытые элементы", "\uE8B7",
                "Скрытые папки и файлы не показываются в Проводнике",
                "Скрытые файлы и папки отображаются полупрозрачными",
                "Скрытые файлы не видны → показаны"),

            // ================= СЛУЖБЫ =================
            new("svc_misc", TweakPreviewSceneKind.Services, "Службы Windows · 8 системных служб", "\uE713",
                "Карты, факс, геолокация, отчёты, родительский контроль и др. на автозапуске",
                "7 служб переведены на запуск «Вручную», RetailDemo отключена",
                "8 служб: Авто → Вручную / Отключена"),
            new("remote_reg", TweakPreviewSceneKind.Services, "Службы Windows · Удалённый реестр", "\uE713",
                "Служба удалённого реестра может принимать запросы по сети",
                "Служба RemoteRegistry отключена",
                "RemoteRegistry → Отключена"),
            new("print_off", TweakPreviewSceneKind.Services, "Службы Windows · Диспетчер печати", "\uE749",
                "Служба Spooler включена для принтеров и печати в PDF",
                "Служба Spooler отключена (печать и PDF перестанут работать)",
                "Spooler: Авто → Отключена (без печати и PDF)"),

            // ================= ОБНОВЛЕНИЯ =================
            new("no_auto_reboot", TweakPreviewSceneKind.Updates, "Центр обновления · Перезагрузка", "\uE777",
                "После плановой установки обновлений возможна автоматическая перезагрузка",
                "Автоперезагрузка не запускается, пока ты работаешь",
                "Автоперезагрузка → отключена при работе"),
            new("no_driver_wu", TweakPreviewSceneKind.Updates, "Центр обновления · Драйверы", "\uE777",
                "Центр обновления может предлагать и ставить драйверы устройств",
                "Драйверы исключены из обновлений Windows, обновлять нужно вручную",
                "Драйверы через Центр обновления → отключены"),
            new("defer_feature", TweakPreviewSceneKind.Updates, "Центр обновления · Отсрочка", "\uE777",
                "Крупные обновления функций приходят по обычному графику Windows",
                "Крупные обновления отложены до 365 дней (зависит от редакции)",
                "Крупные обновления → отсрочка до 365 дней"),
            new("defer_quality_4d", TweakPreviewSceneKind.Updates, "Центр обновления · Отсрочка качества (Policies)", "\uE777",
                "Обновления безопасности и качества ставятся сразу после публикации",
                "Через политики Windows (Policies) обновления качества и безопасности отложены на 4 дня без отключения службы",
                "Патчи сразу → отсрочка на 4 дня через политики"),

            // ================= ЗАЩИТА WINDOWS =================
            new("wpbt_block", TweakPreviewSceneKind.Security, "Загрузка · Таблица WPBT (UEFI)", "\uE83D",
                "Windows при старте может запускать бинарный файл из прошивки UEFI (WPBT)",
                "Запуск WPBT запрещён параметром DisableWpbtExecution=1 после перезагрузки",
                "Выполнение WPBT разрешено → заблокировано при старте"),
            new("uac_quiet", TweakPreviewSceneKind.Security, "Защита · Запрос прав администратора (UAC)", "\uE83D",
                "Перед получением прав администратора Windows спрашивает подтверждение",
                "Подтверждение не запрашивается, любая программа получает права без вопроса",
                "Запрос прав (UAC) → отключён (высокий риск)"),
            new("smartscreen_off", TweakPreviewSceneKind.Security, "Защита · Опасные файлы и сайты (SmartScreen)", "\uE83D",
                "SmartScreen предупреждает о незнакомых файлах и опасных сайтах в Edge",
                "Предупреждения отключены, файлы и сайты не проверяются этим фильтром",
                "Проверка SmartScreen → отключена (высокий риск)"),
            new("defender_off", TweakPreviewSceneKind.Security, "Защита · Защитник Windows (отключение)", "\uE83D",
                "Защита в реальном времени, службы и задачи Защитника работают в фоне",
                "Службы, драйверы, задачи и политики Защитника отключены; брандмауэр работает, можно вернуть",
                "Защитник Windows → глубоко отключён (обратимо)"),
            new("defender_remove", TweakPreviewSceneKind.Security, "Защита · Удаление Защитника Windows", "\uE74D",
                "Защитник Windows, его службы и «Безопасность Windows» установлены в системе",
                "Защитник полностью удалён без безопасного режима; брандмауэр остаётся (без отката)",
                "Защитник Windows → удалён навсегда (высокий риск)"),
            new("edge_remove", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Microsoft Edge", "\uE71D",
                "Microsoft Edge установлен в системе",
                "Microsoft Edge удалён (откат кнопкой недоступен)",
                "Edge установлен → удалён (нужен другой браузер)"),

            // ================= ПРИЛОЖЕНИЯ =================
            new("debloat", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Встроенные и промо-приложения", "\uE71D",
                "Установлены новости, погода, карты, видеоредактор, игры и промо-пакеты",
                "Выбранные пакеты удалены; Калькулятор, Блокнот, Фото и Store остаются",
                "Часть встроенных приложений → удалена (без отката)"),
            new("widgets", TweakPreviewSceneKind.Taskbar, "Панель задач · Виджеты Windows", "\uE7F4",
                "Установлена и показывается панель виджетов с погодой и новостями",
                "Пакет виджетов удалён (возврат только вручную из Microsoft Store)",
                "Панель виджетов → пакет удалён (без отката)"),
            new("xbox_bar", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Xbox Game Bar", "\uE7FC",
                "При нажатии Win+G поверх игр открывается панель Xbox Game Bar",
                "Панель Xbox Game Bar удалена; Xbox и Game Pass остаются",
                "Панель Win+G → удалена (без отката)"),
            new("onedrive", TweakPreviewSceneKind.DesktopAndStart, "Приложения · Microsoft OneDrive", "\uE753",
                "OneDrive работает в фоне и синхронизирует папки с облаком",
                "OneDrive удалён (облачные файлы без копии станут недоступны)",
                "OneDrive → удалён (без отката)")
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
