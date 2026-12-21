// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

// Ход массовых действий — одна очередь, два вида:
//  А) карточка «Установка» в боковой панели «Программ» (InstCard): всё по пунктам, «Остановить», «Повторить для неудавшихся».
//     Перерисовывается, только пока раздел открыт; при возврате в раздел — один раз целиком.
//  Б) строка состояния внизу (InstBar) — у ЛЮБОГО массового действия (установка, удаление, обновления, очистка, настройки…):
//     плавная полоса, процент, ETA и «3 из 5»; по щелчку — список (InstPop), кроме случая, когда тот же список уже в карточке.
// Обычные фоновые действия без счётчика тоже получают полосу: бегущую, если времени пока не знаем, или с оценкой по прошлым запускам.
public partial class MainWindow
{
    private enum QState { Wait, Now, Done, Fail }
    private sealed class QItem { public string Name = ""; public QState State; public string? Note; }
    private readonly record struct QueueProgressView(double Percent, TimeSpan? Eta, int Processed, int Failed, int Waiting, int CurrentIndex);

    private List<QItem>? _q;
    private string _qTitle = "";
    private bool _qRunning, _qStop, _qWired, _qCard;   // _qCard — очередь программ: есть карточка в «Программах»
    private string _qDetail = "";
    private Func<List<string>, Task>? _qRetry;
    private int _qGen;
    private bool _externalJobActive;
    private ActiveJobInfo? _externalJob;
    private DispatcherTimer? _externalJobTimer;
    private DispatcherTimer? _progressClock;
    private bool _progressShowsQueue;
    private bool _qBarHidden;

    // Оценка времени очереди: средняя длительность пункта и момент старта текущего.
    private DateTime _qStartedUtc;
    private DateTime _qStepStartedUtc;
    private double? _qAvgStepSeconds;
    private int _qStepSamples;
    private readonly Dictionary<string, double> _qPaceByTitle = new(StringComparer.OrdinalIgnoreCase);

    // Обычная задача без счётчика. Учим её длительность в памяти, чтобы в следующий раз показать ETA.
    private DateTime _activityStartedUtc;
    private string _activityKey = "";
    private double? _activityExpectedSeconds;
    private double? _activityKnownPercent;
    private readonly Dictionary<string, double> _activityDurations = new(StringComparer.OrdinalIgnoreCase);

    private void InitInstallProgress()
    {
        if (_qWired) return;
        _qWired = true;
        InitRequestQueue();
        BtnInstPopStop.Click += (_, _) =>
        {
            if (!_qRunning) return;
            _qStop = true;
            BtnInstPopStop.IsEnabled = false;
            BtnInstPopStop.Content = "Остановлю после текущей";
            SetStatus("Очередь остановится после завершения текущей задачи");
            RenderInstAll();
            if (InstPop.IsOpen) RenderInstPop();
        };
        // 4 раза в секунду: короткая анимация каждого шага перетекает в следующий, полоса едет непрерывно.
        _progressClock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _progressClock.Tick += (_, _) => OnProgressClockTick();
        Closed += (_, _) => { _progressClock?.Stop(); _externalJobTimer?.Stop(); };
        StatusBar.SizeChanged += (_, _) => UpdateStatusBarLayout();
        Loaded += (_, _) => { UpdateStatusBarLayout(); CheckExternalJob(); };
        // вернулись в «Программы» — карточку перерисовываем один раз; список внизу там не нужен
        PageApps.IsVisibleChanged += (_, _) =>
        {
            if (CardShown) { InstPop.IsOpen = false; RenderInstCard(); }
            RenderInstBar(false);
        };
        // список закрывается сам при щелчке мимо; щелчок по строке, которым его закрыли, не должен тут же открыть снова
        var closedAt = DateTime.MinValue;
        InstPop.Closed += (_, _) => closedAt = DateTime.Now;
        InstBar.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            bool canOpen = (_progressShowsQueue && !CardShown) || _requestQueue.Count > 0;
            if (!canOpen) return;   // в «Программах» список программ уже в карточке справа
            if ((DateTime.Now - closedAt).TotalMilliseconds < 300) return;
            InstPop.IsOpen = !InstPop.IsOpen;
            if (InstPop.IsOpen) RenderInstPop();
        };
    }

    /// <summary>Карточка справа сейчас на экране: очередь программ, открыты «Программы» и правая колонка не скрыта.</summary>
    private bool CardShown => _qCard && PageApps.IsVisible && !PageApps.SideHidden;

    /// <summary>Новая очередь (из потока окна) — для любого массового действия: полоска внизу будет всегда.
    /// card — это программы: ещё и карточка в «Программах»; retry — чем повторить для неудавшихся (null — кнопки нет).</summary>
    private readonly System.Threading.AsyncLocal<int?> _queueOperation = new();
    private void QueueStart(string title, IEnumerable<string> names, Func<List<string>, Task>? retry = null, bool card = false)
    {
        _q = names.Select(n => new QItem { Name = n, State = QState.Wait }).ToList();
        if (_q.Count == 0) { _q = null; return; }
        _qTitle = title; _qRunning = true; _qStop = false; _qDetail = ""; _qRetry = retry; _qCard = card; _qGen++;
        _queueOperation.Value = _qGen;
        _qStartedUtc = DateTime.UtcNow;
        _qStepStartedUtc = DateTime.UtcNow;
        _qAvgStepSeconds = _qPaceByTitle.TryGetValue(title, out var learnedPace) ? learnedPace : null;
        _qStepSamples = 0;
        _qBarHidden = false;
        ResetProgressBar();
        if (!card) { InstCard.Visibility = Visibility.Collapsed; _instNowText = null; }
        UpdateAdminLoginEnabled();
        RenderInstAll();
    }

    /// <summary>Массовое действие целиком: очередь внизу, работа в фоне (Busy), пункт за пунктом.
    /// work — для одного пункта, возвращает успех и причину неудачи. false — не запущено (Merno занят).</summary>
    private async Task<bool> QueueRun<T>(string title, string busyText, IList<T> items, Func<T, string> name, Func<T, (bool Ok, string? Note)> work,
                                         List<string>? failed = null, List<string>? incomplete = null)
    {
        if (_busy) { SetStatus("Дождитесь завершения текущего действия"); return false; }
        QueueStart(title, items.Select(name));
        var states = new QState[items.Count];
        bool ran = await Busy(busyText, () =>
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (_qStop) break;
                states[i] = QState.Now;
                QueueSet(i, QState.Now);
                try
                {
                    var (ok, note) = work(items[i]);
                    states[i] = ok ? QState.Done : QState.Fail;
                    if (!ok && failed != null) lock (failed) failed.Add(name(items[i]));
                    QueueSet(i, states[i], note);
                }
                catch (Exception ex)
                {
                    states[i] = QState.Fail;
                    if (failed != null) lock (failed) failed.Add(name(items[i]));
                    Log.Warn($"{name(items[i])}: {ex.Message}");
                    QueueSet(i, QState.Fail, ForPerson(ex));
                }
            }
        });
        if (incomplete != null)
        {
            for (int i = 0; i < items.Count; i++)
                if (states[i] == QState.Wait || states[i] == QState.Now) incomplete.Add(name(items[i]));
        }
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);   // дождаться последних QueueSet
        QueueFinish();
        return ran;
    }

    /// <summary>Один долгий шаг без деления на пункты (драйверы и обновления Windows ставятся одной командой).</summary>
    /// Идёт в фоне, пока можно начать другое — поэтому возвращает номер очереди: если за это время началась новая, её не трогаем.
    private int QueueSingle(string title, string what) { QueueStart(title, new[] { what }); QueueSet(0, QState.Now); return _qGen; }
    private void QueueSingleDetail(int gen, string text) { if (gen == _qGen) QueueDetail(text); }
    private void QueueSingleDone(int gen, bool ok, string? note = null)
    {
        if (gen != _qGen) return;
        QueueSet(0, ok ? QState.Done : QState.Fail, note);
        Dispatcher.BeginInvoke(new Action(() => { if (gen == _qGen) QueueFinish(); }), DispatcherPriority.Background);
    }

    /// <summary>Состояние пункта. Можно звать из фонового потока.</summary>
    private void QueueSet(int i, QState st, string? note = null)
    {
        int generation = _queueOperation.Value ?? _qGen;
        DateTime at = DateTime.UtcNow;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (generation != _qGen || _q == null || i < 0 || i >= _q.Count) return;
            var was = _q[i].State;
            _q[i].State = st; _q[i].Note = note;
            if (st == QState.Now) { _qDetail = ""; _qStepStartedUtc = at; }
            else if (was == QState.Now && (st == QState.Done || st == QState.Fail)) RecordQueueStep(at);
            RenderInstAll();
        }));
    }

    /// <summary>Запоминает, сколько шёл завершённый пункт, и сглаживает среднее для следующих.</summary>
    private void RecordQueueStep(DateTime endedUtc)
    {
        double seconds = (endedUtc - _qStepStartedUtc).TotalSeconds;
        if (seconds < 0.05) seconds = 0.2;   // слишком быстрые пункты не должны обнулять прогноз
        _qAvgStepSeconds = StatusProgressMath.BlendAverage(_qAvgStepSeconds, Math.Clamp(seconds, 0.2, 7200));
        _qStepSamples++;
        _qStepStartedUtc = endedUtc;
    }

    private void QueueFinish()
    {
        if (_queueOperation.Value is int generation && generation != _qGen) return;
        if (_q == null) return;
        _qRunning = false; _qDetail = ""; _qBarHidden = false;
        if (_qAvgStepSeconds is double avg && _qStepSamples > 0) _qPaceByTitle[_qTitle] = avg;
        UpdateAdminLoginEnabled();
        foreach (var it in _q.Where(x => x.State == QState.Now)) it.State = QState.Wait;   // остановили посреди — не «сейчас»
        RenderInstAll();
        // строка внизу гаснет сама через 10 секунд, если ничего нового не началось; карточка остаётся до «Скрыть»
        int gen = _qGen;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (gen == _qGen && !_qRunning)
            {
                _qBarHidden = true;
                InstPop.IsOpen = false;
                RenderStatusProgress();
            }
        };
        t.Start();
    }

    /// <summary>Что сейчас делает winget («скачиваю — 23 МБ · 0:41»). Раз в секунду — поэтому трогаем только текст.</summary>
    private void QueueDetail(string p)
    {
        if (!_qRunning) return;
        // Apps.Progress присылает «Имя: этап…», а строка очереди уже пишет «Сейчас: Имя · …».
        // Не повторяем имя дважды; сообщения helper-процесса сюда приходят уже без префикса.
        var current = _q?.FirstOrDefault(x => x.State == QState.Now)?.Name;
        if (!string.IsNullOrEmpty(current) && p.StartsWith(current + ": ", StringComparison.OrdinalIgnoreCase))
            p = p[(current.Length + 2)..];
        _qDetail = p;
        RenderStatusProgress();
        if (CardShown && _instNowText != null) _instNowText.Text = QueueCardText(NowLine());
        if (InstPop.IsOpen) RenderInstPop();
    }

    private string NowLine()
    {
        var cur = _q?.FirstOrDefault(x => x.State == QState.Now);
        return cur == null ? "" : "Сейчас: " + cur.Name + (_qDetail.Length > 0 ? " · " + _qDetail : "");
    }

    private string QueueCardText(string text)
    {
        if (!_qRunning || _q == null) return text;
        var eta = BuildQueueProgress().Eta;
        return eta == null ? text : text + " · " + StatusProgressMath.FormatEta(eta);
    }

    private void RenderInstAll()
    {
        RenderInstBar(true);
        if (CardShown) RenderInstCard();   // вне раздела карточку не трогаем — пустая работа
        if (InstPop.IsOpen) RenderInstPop();
    }

    // ---------- Общая нижняя полоска: очередь, фоновая задача или обычное действие ----------

    private void CheckExternalJob()
    {
        var info = ActiveJobState.TryReadAlive();
        if (info != null && info.HelperPid != Environment.ProcessId)
        {
            bool wasActive = _externalJobActive;
            _externalJobActive = true;
            _externalJob = info;
            if (!wasActive)
            {
                UpdateAdminLoginEnabled();
                if (!_qRunning)
                {
                    _qBarHidden = true;   // старый итог не должен всплыть после фоновой задачи
                    ResetProgressBar();
                }
            }
            RenderStatusProgress();
            if (_externalJobTimer == null)
            {
                _externalJobTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                _externalJobTimer.Tick += (_, _) => CheckExternalJob();
            }
            if (!_externalJobTimer.IsEnabled) _externalJobTimer.Start();
            return;
        }

        if (_externalJobActive)
        {
            _externalJobActive = false;
            _externalJob = null;
            _externalJobTimer?.Stop();
            UpdateAdminLoginEnabled();
            SetStatus("Фоновая задача завершена");
            RenderStatusProgress();
            if (_requestQueue.Count > 0) ScheduleQueueDrain();
            else RefreshActivePageAfterExternalJob();
        }
    }

    private void RefreshActivePageAfterExternalJob()
    {
        if (_busy) return;
        if (PageApps.IsVisible) { _appsBuilt = false; Fire(BuildAppsAsync, "Программы"); }
        else if (PageUninstall.IsVisible) Fire(BuildUninstallAsync, "Установленные");
        else if (PageClean.IsVisible) { _cleanBuilt = false; EnsureCleanBuilt(); }
        else if (PageTweaks.IsVisible) Fire(BuildTweaksAsync, "Настройки Windows");
        else if (PageDrivers.IsVisible) Fire(BuildDriversAsync, "Драйверы");
        else Fire(CheckAsync, "Проверка");
    }

    private void RenderInstBar(bool _) => RenderStatusProgress();

    private bool CompactStatusBar => StatusBar.ActualWidth > 0 && StatusBar.ActualWidth < 700;
    private bool _compactStatusBar;

    /// <summary>На узком окне (и при крупном масштабе интерфейса) прячем заголовок задачи, чтобы не давить текст слева.</summary>
    private void UpdateStatusBarLayout()
    {
        if (StatusBar == null || InstTitle == null || InstCount == null) return;
        bool compact = CompactStatusBar;
        if (_compactStatusBar == compact) return;
        _compactStatusBar = compact;
        InstTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (_q != null || _busy || _externalJobActive) RenderStatusProgress();
    }

    private void ResetProgressBar()
    {
        InstProgressBar.IsIndeterminate = false;
        InstProgressBar.IsActive = false;
        InstProgressBar.ClearValue(Control.ForegroundProperty);
        InstProgressBar.GoTo(0, animate: false);
    }

    private void RenderStatusProgress()
    {
        if (InstBar == null || InstProgressBar == null) return;

        bool queueActive = _qRunning && _q != null && _q.Count > 0;
        bool externalActive = _externalJobActive && _externalJob != null && !queueActive;
        bool activityActive = _busy && !queueActive && !externalActive;
        bool queueDone = !queueActive && !externalActive && !activityActive && _q != null && _q.Count > 0 && !_qBarHidden;

        if (queueActive) { _progressShowsQueue = true; RenderQueueBar(); }
        else if (externalActive) { _progressShowsQueue = _externalJob!.Items.Count > 0; RenderExternalBar(_externalJob!); }
        else if (activityActive) { _progressShowsQueue = false; RenderActivityBar(); }
        else if (queueDone) { _progressShowsQueue = true; RenderQueueBar(); }
        else
        {
            _progressShowsQueue = false;
            InstBar.Visibility = Visibility.Collapsed;
            InstProgressBar.Visibility = Visibility.Collapsed;
            InstProgressBar.IsActive = false;
            _progressClock?.Stop();
            if (InstPop.IsOpen) InstPop.IsOpen = false;
            return;
        }

        InstBar.Visibility = Visibility.Visible;
        InstProgressBar.Visibility = Visibility.Visible;
        if (!_progressShowsQueue && _requestQueue.Count == 0 && InstPop.IsOpen) InstPop.IsOpen = false;
        bool canList = (_progressShowsQueue && !CardShown) || _requestQueue.Count > 0;
        InstToggle.Visibility = canList ? Visibility.Visible : Visibility.Collapsed;
        InstBar.Cursor = canList ? System.Windows.Input.Cursors.Hand : null;
        InstBar.ToolTip = canList ? "Нажмите, чтобы открыть список" : null;

        bool live = queueActive || externalActive || activityActive;
        if (live)
        {
            if (_progressClock != null && !_progressClock.IsEnabled) _progressClock.Start();
        }
        else _progressClock?.Stop();
    }

    private void OnProgressClockTick()
    {
        if (!_busy && !_qRunning && !_externalJobActive)
        {
            _progressClock?.Stop();
            return;
        }
        RenderStatusProgress();
    }

    private QueueProgressView BuildQueueProgress()
    {
        var q = _q;
        if (q == null || q.Count == 0) return new QueueProgressView(0, null, 0, 0, 0, -1);

        int processed = 0, failed = 0, waiting = 0, currentIndex = -1;
        for (int i = 0; i < q.Count; i++)
        {
            switch (q[i].State)
            {
                case QState.Done: processed++; break;
                case QState.Fail: processed++; failed++; break;
                case QState.Wait: waiting++; break;
                case QState.Now: if (currentIndex < 0) currentIndex = i; break;
            }
        }

        double fraction = 0;
        TimeSpan stepElapsed = DateTime.UtcNow - _qStepStartedUtc;
        if (_qRunning && currentIndex >= 0)
            fraction = StatusProgressMath.CurrentFraction(stepElapsed, _qAvgStepSeconds);

        double units = Math.Min(q.Count, processed + fraction);
        double percent = units * 100.0 / q.Count;
        if (_qRunning) percent = Math.Min(99, percent);

        TimeSpan? eta = null;
        double? estimateSeconds = currentIndex >= 0
            ? StatusProgressMath.EffectiveStepSeconds(stepElapsed, _qAvgStepSeconds)
            : _qAvgStepSeconds;
        if (_qRunning && estimateSeconds is > 0)
            eta = StatusProgressMath.RemainingByAverage(Math.Max(0, q.Count - processed - fraction), estimateSeconds);

        return new QueueProgressView(percent, eta, processed, failed, waiting, currentIndex);
    }

    private void RenderQueueBar()
    {
        if (_q == null || _q.Count == 0) return;
        var view = BuildQueueProgress();
        int n = _q.Count;
        bool running = _qRunning;
        bool estimating = running && _qAvgStepSeconds is not > 0;

        InstProgressBar.IsIndeterminate = estimating;
        InstProgressBar.IsActive = running && !estimating;
        InstProgressBar.ClearValue(Control.ForegroundProperty);
        if (!running)
        {
            bool fullSuccess = view.Failed == 0 && view.Waiting == 0 && view.Processed == n;
            InstProgressBar.Foreground = view.Failed > 0 ? B("Bad") : fullSuccess ? B("Accent") : B("Warn");
        }

        InstTitle.Text = _qTitle;
        InstCount.Visibility = running || !CompactStatusBar ? Visibility.Visible : Visibility.Collapsed;
        InstCount.Text = running
            ? $"{(view.CurrentIndex >= 0 ? view.CurrentIndex + 1 : view.Processed)} из {n}"
            : (view.Failed + view.Waiting == 0 ? $"готово {view.Processed} из {n}" : $"обработано {view.Processed} из {n}");
        InstPercent.Visibility = estimating ? Visibility.Collapsed : Visibility.Visible;
        if (estimating)
        {
            // Пока нет ни одного замера, честнее показать бегущую полосу, чем пустую дорожку с 0 %.
            TimeSpan waited = DateTime.UtcNow - _qStartedUtc;
            InstEta.Text = "· " + (waited.TotalSeconds < 8 ? "Оцениваю время…" : $"идёт {StatusProgressMath.FormatElapsed(waited)}");
            InstProgressBar.GoTo(0, animate: false);
        }
        else
        {
            InstPercent.Text = StatusProgressMath.FormatPercent(view.Percent, running);
            InstEta.Text = "· " + (running ? StatusProgressMath.FormatEta(view.Eta) : QueueOutcomeText(view));
            InstProgressBar.GoTo(view.Percent, animate: true);
        }

        if (running && _busy)
        {
            var cur = view.CurrentIndex >= 0 && view.CurrentIndex < n ? _q[view.CurrentIndex] : null;
            string line = cur != null
                ? $"{_qTitle}: {cur.Name}" + (_qDetail.Length > 0 ? " · " + _qDetail : " · сейчас")
                : (_busyText.Length > 0 ? _busyText : _qTitle + "…");
            Status.Text = FirstSentence(line);
            Status.Foreground = B("Sub");
        }
    }

    private static string QueueOutcomeText(QueueProgressView view) =>
        view.Waiting > 0 && view.Failed > 0 ? "остановлено, есть ошибки"
        : view.Waiting > 0 ? "остановлено"
        : view.Failed > 0 ? "есть ошибки"
        : "завершено";

    private static (int Done, int Total, int CurrentIndex, double? Percent, bool Indeterminate, string CountText, string EtaText) BuildExternalProgressView(ActiveJobInfo info, DateTime now)
    {
        DateTime started = info.StartedUtc == default ? now : info.StartedUtc;
        if (started > now) started = now;
        TimeSpan elapsed = now - started;

        bool hasItems = info.Items.Count > 0;
        int total = hasItems ? info.Items.Count : Math.Max(0, info.Total);
        int done = hasItems
            ? info.Items.Count(x => ActiveJobInfo.IsTerminalState(x.State))
            : (total > 0 ? Math.Clamp(info.Done, 0, total) : 0);
        int currentIndex = hasItems
            ? info.Items.FindIndex(x => string.Equals(x.State, "Now", StringComparison.OrdinalIgnoreCase))
            : -1;

        if (total <= 0)
            return (0, 0, -1, null, true, "", $"идёт {StatusProgressMath.FormatElapsed(elapsed)}");

        // An older helper build could inflate Done up to Total from winget log lines before finishing.
        // Without a real item list, avoid freezing at "28 из 28 · почти готово" while steps still change.
        if (!hasItems && done >= total)
            return (done, total, -1, null, true, "", $"идёт {StatusProgressMath.FormatElapsed(elapsed)}");

        int displayCurrent = currentIndex >= 0 ? currentIndex + 1 : Math.Min(total, done);
        string countText = $"{displayCurrent} из {total}";

        if (done <= 0)
        {
            string eta = elapsed.TotalSeconds < 8 ? "Оцениваю время…" : $"идёт {StatusProgressMath.FormatElapsed(elapsed)}";
            return (0, total, currentIndex, null, true, countText, eta);
        }

        double rawUnits = done + (currentIndex >= 0 ? 0.35 : 0);
        double rawPercent = Math.Min(99, rawUnits * 100.0 / total);
        string etaText = done < total
            ? StatusProgressMath.FormatEta(StatusProgressMath.RemainingByRate(done, total, elapsed))
            : $"идёт {StatusProgressMath.FormatElapsed(elapsed)}";
        return (done, total, currentIndex, rawPercent, false, countText, etaText);
    }

    private void RenderExternalBar(ActiveJobInfo info)
    {
        DateTime now = DateTime.UtcNow;
        var view = BuildExternalProgressView(info, now);

        string step = string.IsNullOrWhiteSpace(info.CurrentStep) ? info.Title : info.CurrentStep;
        if (string.IsNullOrWhiteSpace(step)) step = "Выполняется фоновая задача";
        SetStatus($"Выполняется в фоне: {step}", detectError: false);

        InstProgressBar.ClearValue(Control.ForegroundProperty);
        InstTitle.Text = string.IsNullOrWhiteSpace(info.Title) ? "Фоновая задача" : info.Title;
        if (view.CountText.Length > 0)
        {
            InstCount.Visibility = Visibility.Visible;
            InstCount.Text = view.CountText;
        }
        else
        {
            InstCount.Visibility = Visibility.Collapsed;
            InstCount.Text = "";
        }

        if (view.Indeterminate || view.Percent == null)
        {
            InstPercent.Visibility = Visibility.Collapsed;
            InstProgressBar.IsIndeterminate = true;
            InstProgressBar.IsActive = false;
            InstProgressBar.GoTo(0, animate: false);
        }
        else
        {
            InstPercent.Visibility = Visibility.Visible;
            InstPercent.Text = StatusProgressMath.FormatPercent(view.Percent.Value, running: true);
            InstProgressBar.IsIndeterminate = false;
            InstProgressBar.IsActive = true;
            InstProgressBar.GoTo(view.Percent.Value, animate: true);
        }
        InstEta.Text = "· " + view.EtaText;

        if (InstPop.IsOpen && info.Items.Count > 0)
            RenderInstPop();
    }

    // ---------- Обычные действия без счётчика (Busy) ----------

    private static string NormalizeActivityKey(string? text)
    {
        string s = (text ?? "").Trim().TrimEnd('…', '.', ':').Trim();
        if (s.Length > 120) s = s[..120];
        return s.ToLowerInvariant();
    }

    private void RememberActivityDuration()
    {
        if (_activityStartedUtc == default || _activityKey.Length == 0) return;
        double seconds = (DateTime.UtcNow - _activityStartedUtc).TotalSeconds;
        if (seconds < 0.6 || seconds > 86_400) return;
        double? previous = _activityDurations.TryGetValue(_activityKey, out var old) ? old : null;
        _activityDurations[_activityKey] = StatusProgressMath.BlendAverage(previous, seconds) ?? seconds;
    }

    private double? ExpectedActivitySeconds(string key) =>
        _activityDurations.TryGetValue(key, out var seconds) && seconds > 0.5 ? seconds : null;

    /// <summary>SetBusy(true): начинаем обычную задачу. Если она уже делалась, сразу показываем знакомый ETA.</summary>
    private void OnBusyStarted(string status)
    {
        _activityKey = NormalizeActivityKey(status);
        _activityStartedUtc = DateTime.UtcNow;
        _activityExpectedSeconds = ExpectedActivitySeconds(_activityKey);
        _activityKnownPercent = null;
        if (!_qRunning) ResetProgressBar();
        RenderStatusProgress();
    }

    /// <summary>SetBusy(false): запоминаем фактическую длительность и убираем полосу активности.</summary>
    private void OnBusyEnded()
    {
        RememberActivityDuration();
        _activityStartedUtc = default;
        _activityKey = "";
        _activityExpectedSeconds = null;
        _activityKnownPercent = null;
        RenderStatusProgress();
    }

    /// <summary>Переход обычной задачи на новый этап: секундомер и прогноз начинаются заново.</summary>
    private void StartActivityPhase(string status)
    {
        if (!_busy) return;
        RememberActivityDuration();
        _activityKey = NormalizeActivityKey(status);
        _activityStartedUtc = DateTime.UtcNow;
        _activityExpectedSeconds = ExpectedActivitySeconds(_activityKey);
        _activityKnownPercent = null;
        if (!_qRunning) ResetProgressBar();
        SetStatus(status, detectError: false);
        RenderStatusProgress();
    }

    /// <summary>Точный процент от загрузчика (например, скачивание обновления Merno). ETA считается по скорости.</summary>
    private void SetActivityPercent(double percent)
    {
        if (!_busy) return;
        _activityKnownPercent = Math.Clamp(percent, 0, 100);
        RenderStatusProgress();
    }

    private void RenderActivityBar()
    {
        DateTime now = DateTime.UtcNow;
        TimeSpan elapsed = _activityStartedUtc == default ? TimeSpan.Zero : now - _activityStartedUtc;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

        InstProgressBar.ClearValue(Control.ForegroundProperty);
        InstTitle.Text = "Выполняется";
        InstCount.Text = "";
        InstCount.Visibility = Visibility.Collapsed;

        bool indeterminate = false;
        double percent = 0;
        string etaText;
        if (_activityKnownPercent is double known)
        {
            percent = Math.Clamp(known, 0, 100);
            etaText = StatusProgressMath.FormatEta(StatusProgressMath.RemainingByRate(percent, 100, elapsed));
        }
        else if (_activityExpectedSeconds is double expected && expected > 0 && elapsed.TotalSeconds <= expected * 1.5)
        {
            // По прошлой длительности доходим максимум до 97 %. Если оценка явно устарела,
            // ниже возвращаемся к бегущей полосе и секундомеру вместо вечного «почти готово».
            percent = Math.Min(97, elapsed.TotalSeconds / expected * 100);
            etaText = StatusProgressMath.FormatEta(TimeSpan.FromSeconds(Math.Max(0, expected - elapsed.TotalSeconds)));
        }
        else
        {
            indeterminate = true;
            etaText = elapsed.TotalSeconds < 2 ? "Оцениваю время…" : $"идёт {StatusProgressMath.FormatElapsed(elapsed)}";
        }

        InstProgressBar.IsIndeterminate = indeterminate;
        InstProgressBar.IsActive = !indeterminate;
        if (indeterminate)
        {
            InstPercent.Visibility = Visibility.Collapsed;
            InstProgressBar.GoTo(0, animate: false);
        }
        else
        {
            InstPercent.Visibility = Visibility.Visible;
            InstPercent.Text = StatusProgressMath.FormatPercent(percent, running: true);
            InstProgressBar.GoTo(percent, animate: true);
        }
        InstEta.Text = etaText;
    }

    private void RenderInstPop()
    {
        if (!_qRunning && _externalJobActive && _externalJob != null && _externalJob.Items.Count > 0)
        {
            RenderExternalPop(_externalJob);
            RenderPendingQueuePopup();
            return;
        }
        if (_q == null || _q.Count == 0)
        {
            if (_requestQueue.Count > 0)
            {
                InstPopTitle.Text = string.IsNullOrWhiteSpace(_busyText) ? "Выполняется" : _busyText;
                if (InstBar.ActualWidth > 0) InstPop.HorizontalOffset = InstBar.ActualWidth - InstPopCard.Width;
                InstPopMeta.Text = "сейчас";
                InstPopBar.ClearValue(Control.ForegroundProperty);
                InstPopBar.IsIndeterminate = true;
                InstPopBar.IsActive = false;
                InstPopBar.GoTo(0, animate: false);
                InstPopList.Children.Clear();
                BtnInstPopStop.Visibility = Visibility.Collapsed;
                RenderPendingQueuePopup();
            }
            return;
        }
        var view = BuildQueueProgress();
        InstPopTitle.Text = _qTitle;
        // Popup с выравниванием по левому краю цели; сдвигаем его так, чтобы правый край
        // списка совпал с правым краем блока прогресса, а не вылезал за окно.
        if (InstBar.ActualWidth > 0) InstPop.HorizontalOffset = InstBar.ActualWidth - InstPopCard.Width;
        if (_qRunning)
            InstPopMeta.Text = $"{(view.CurrentIndex >= 0 ? view.CurrentIndex + 1 : view.Processed)} из {_q.Count} · {StatusProgressMath.FormatEta(view.Eta)}";
        else
            InstPopMeta.Text = (view.Failed + view.Waiting == 0 ? $"готово {view.Processed} из {_q.Count}" : $"обработано {view.Processed} из {_q.Count}") +
                               " · " + QueueOutcomeText(view);

        InstPopBar.ClearValue(Control.ForegroundProperty);
        bool estimating = _qRunning && _qAvgStepSeconds is not > 0;
        InstPopBar.IsIndeterminate = estimating;
        InstPopBar.IsActive = _qRunning && !estimating;
        if (!_qRunning)
        {
            bool fullSuccess = view.Failed == 0 && view.Waiting == 0 && view.Processed == _q.Count;
            InstPopBar.Foreground = view.Failed > 0 ? B("Bad") : fullSuccess ? B("Accent") : B("Warn");
        }
        InstPopBar.GoTo(estimating ? 0 : view.Percent, animate: !estimating);

        InstPopList.Children.Clear();
        foreach (var it in _q) InstPopList.Children.Add(QRow(it));
        bool canStop = _qRunning && _q.Count > 1;
        BtnInstPopStop.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;
        if (canStop)
        {
            BtnInstPopStop.Content = _qStop ? "Остановлю после текущей" : "Остановить после текущей";
            BtnInstPopStop.IsEnabled = !_qStop;
        }
        RenderPendingQueuePopup();
    }

    private void RenderExternalPop(ActiveJobInfo info)
    {
        var view = BuildExternalProgressView(info, DateTime.UtcNow);
        InstPopTitle.Text = string.IsNullOrWhiteSpace(info.Title) ? "Фоновая задача" : info.Title;
        if (InstBar.ActualWidth > 0) InstPop.HorizontalOffset = InstBar.ActualWidth - InstPopCard.Width;
        InstPopMeta.Text = view.CountText.Length > 0 ? $"{view.CountText} · {view.EtaText}" : view.EtaText;

        InstPopBar.ClearValue(Control.ForegroundProperty);
        InstPopBar.IsIndeterminate = view.Indeterminate || view.Percent == null;
        InstPopBar.IsActive = !InstPopBar.IsIndeterminate;
        InstPopBar.GoTo(view.Percent ?? 0, animate: !InstPopBar.IsIndeterminate);

        InstPopList.Children.Clear();
        BtnInstPopStop.Visibility = Visibility.Collapsed;
        foreach (var it in info.Items)
        {
            var st = it.State switch
            {
                var s when string.Equals(s, "Done", StringComparison.OrdinalIgnoreCase) => QState.Done,
                var s when string.Equals(s, "Failed", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(s, "Fail", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(s, "Skipped", StringComparison.OrdinalIgnoreCase) => QState.Fail,
                var s when string.Equals(s, "Now", StringComparison.OrdinalIgnoreCase) => QState.Now,
                _ => QState.Wait
            };
            InstPopList.Children.Add(QRow(new QItem { Name = it.Name, State = st, Note = it.Note }));
        }
    }

    // ---------- А: карточка в «Программах» ----------
    private TextBlock? _instNowText;

    internal static (string Title, double ProgressPercent, bool IsFullSuccess, string Summary) SummarizeQueueCard(
        string queueTitle, bool running, int done, int fails, int wait, int currentIndex,
        string nowLine, IReadOnlyList<string> failedNames, IReadOnlyList<string> waitNames)
    {
        int n = Math.Max(1, done + fails + wait);
        if (running)
        {
            double pctRun = Math.Min(99, (done + fails + (currentIndex >= 0 ? 0.35 : 0)) * 100.0 / n);
            return (queueTitle, pctRun, false, nowLine);
        }

        double pct = (done + fails) * 100.0 / n;
        bool fullSuccess = fails == 0 && wait == 0 && done > 0;
        string title = fails > 0
            ? queueTitle + ": есть ошибки"
            : wait > 0
                ? queueTitle + ": остановлено"
                : (queueTitle == "Удаление" ? "Всё удалено" : "Всё установлено");

        string summary;
        if (fails > 0 && wait > 0)
            summary = "Не получилось: " + string.Join(", ", failedNames) + ". Остановлено: " + string.Join(", ", waitNames);
        else if (fails > 0)
            summary = "Не получилось: " + string.Join(", ", failedNames);
        else if (wait > 0)
            summary = "Остановлено. Остались в очереди: " + string.Join(", ", waitNames);
        else
            summary = "Завершено.";

        return (title, pct, fullSuccess, summary);
    }

    private void RenderInstCard()
    {
        if (_q == null || _q.Count == 0 || !_qCard) { InstCard.Visibility = Visibility.Collapsed; _instNowText = null; return; }
        InstCard.Visibility = Visibility.Visible;
        InstCardBody.Children.Clear();
        int n = _q.Count, done = _q.Count(x => x.State == QState.Done), fails = _q.Count(x => x.State == QState.Fail),
            wait = _q.Count(x => x.State == QState.Wait), idx = _q.FindIndex(x => x.State == QState.Now);

        var card = SummarizeQueueCard(_qTitle, _qRunning, done, fails, wait, idx, NowLine(),
            _q.Where(x => x.State == QState.Fail).Select(x => x.Name).ToList(),
            _q.Where(x => x.State == QState.Wait).Select(x => x.Name).ToList());
        var view = BuildQueueProgress();

        var head = new DockPanel();
        string cardCount = _qRunning
            ? $"{(idx >= 0 ? idx + 1 : view.Processed)} из {n}"
            : (view.Failed + view.Waiting == 0 ? $"готово {view.Processed} из {n}" : $"обработано {view.Processed} из {n}");
        var cnt = new TextBlock { Text = cardCount, Style = (Style)FindResource("SubText"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(cnt, Dock.Right); head.Children.Add(cnt);
        head.Children.Add(new TextBlock { Text = card.Title, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text") });
        InstCardBody.Children.Add(head);

        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = _qRunning ? view.Percent : card.ProgressPercent, Height = 6, Margin = new Thickness(0, 10, 0, 0) };
        if (!_qRunning) bar.Foreground = card.IsFullSuccess ? B("Accent") : B("Warn");
        InstCardBody.Children.Add(bar);

        _instNowText = new TextBlock { Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 8, 0, 4), TextWrapping = TextWrapping.Wrap, Text = _qRunning ? QueueCardText(card.Summary) : card.Summary };
        InstCardBody.Children.Add(_instNowText);
        foreach (var it in _q) InstCardBody.Children.Add(QRow(it));

        var btns = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (_qRunning)
        {
            var stop = new Button { Content = _qStop ? "Остановка после текущей" : "Остановить после текущей", Style = (Style)FindResource("ActionNeutral"), IsEnabled = !_qStop, Margin = new Thickness(0, 0, 8, 0) };
            stop.Click += (_, _) => { _qStop = true; RenderInstCard(); };
            btns.Children.Add(stop);
        }
        else
        {
            var failed = _q.Where(x => x.State == QState.Fail || x.State == QState.Wait).Select(x => x.Name).ToList();
            if (failed.Count > 0 && _qRetry != null)
            {
                var again = new Button { Content = "Повторить для неудавшихся", Style = (Style)FindResource("ActionInstall"), Margin = new Thickness(0, 0, 8, 0) };
                var retry = _qRetry;
                again.Click += (_, _) => Fire(() => retry(failed), "Повтор установки");
                btns.Children.Add(again);
            }
            var hide = new Button { Content = "Скрыть", Style = (Style)FindResource("ActionNeutral") };
            hide.Click += (_, _) => { _q = null; RenderInstAll(); };
            btns.Children.Add(hide);
        }
        InstCardBody.Children.Add(btns);
    }

    /// <summary>Пункт очереди: кружок состояния, название и что с ним.</summary>
    private FrameworkElement QRow(QItem it)
    {
        var dp = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var (glyph, brush) = it.State switch
        {
            QState.Done => (Glyph.Check, "Ok"), QState.Fail => (Glyph.Warn, "Bad"), QState.Now => ("", "Accent"), _ => ("", "Sub")
        };
        var ic = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B(brush), Width = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(ic, Dock.Left); dp.Children.Add(ic);
        string tail = it.State switch { QState.Done => "готово", QState.Fail => "не получилось", QState.Now => "сейчас", _ => "в очереди" };
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                                 Foreground = it.State == QState.Now ? B("Text") : B("Sub"), FontWeight = it.State == QState.Now ? FontWeights.SemiBold : FontWeights.Normal,
                                 ToolTip = string.IsNullOrEmpty(it.Note) ? null : it.Note };
        tb.Inlines.Add(new System.Windows.Documents.Run(it.Name));
        tb.Inlines.Add(new System.Windows.Documents.Run(": " + tail) { Foreground = B("Sub"), FontWeight = FontWeights.Normal });
        dp.Children.Add(tb);
        return dp;
    }
}
