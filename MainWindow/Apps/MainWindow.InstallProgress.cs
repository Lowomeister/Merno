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
    private sealed class QItem { public string Name = ""; public QState State; public string? Note; }
    private sealed class InstPopRowHandle
    {
        public required DockPanel Row { get; init; }
        public required TextBlock Icon { get; init; }
        public required TextBlock Text { get; init; }
        public required System.Windows.Documents.Run NameRun { get; init; }
        public required System.Windows.Documents.Run TailRun { get; init; }
        public QState State { get; set; }
        public string Name { get; set; } = "";
        public string? Note { get; set; }
    }
    private readonly record struct QueueProgressView(double Percent, TimeSpan? Eta, int Processed, int Failed, int Waiting, int CurrentIndex,
        int Skipped = 0, int Unverified = 0)
    {
        public bool Successful => Failed + Waiting + Skipped + Unverified == 0;
    }

    private List<QItem>? _q;
    private readonly List<InstPopRowHandle> _instPopRows = new();
    private int _instPopGen = -1;
    private string _qTitle = "";
    private bool _qRunning, _qWired, _qCard;   // _qCard — очередь программ: есть карточка в «Программах»
    private bool _qCanStop;
    private bool _qCanCancelCurrent;
    private bool _qSkippingCurrent;
    private bool _qWasStopped;
    private readonly object _qCancelLock = new();
    private CancellationTokenSource? _qStopCts;
    private CancellationTokenSource? _qSkipCts;
    private CancellationToken QueueStopToken { get; set; }
    private bool _qStop => QueueStopToken.IsCancellationRequested;
    private string _qDetail = "";
    private double? _qStepDownloadPercent;
    private Func<List<string>, Task>? _qRetry;
    private int _qGen;
    private DispatcherTimer? _progressClock;
    private DispatcherTimer? _qBarHideTimer;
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
        BtnInstBarCancel.Click += (_, e) => { e.Handled = true; RequestQueueStop(); };
        BtnInstPopSkip.Click += (_, _) => RequestQueueSkipCurrent();
        BtnInstPopStop.Click += (_, _) => RequestQueueStop();
        // 4 раза в секунду: короткая анимация каждого шага перетекает в следующий, полоса едет непрерывно.
        _progressClock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _progressClock.Tick += (_, _) => OnProgressClockTick();
        Closed += (_, _) =>
        {
            _progressClock?.Stop();
            _qBarHideTimer?.Stop();
            _qBarHideTimer = null;
            CancelAndDisposeQueueTokens();
            CancelAppSearchDebounce();
            _appsSearchCoordinator.CancelCurrent();
        };
        StatusBar.SizeChanged += (_, _) => UpdateStatusBarLayout();
        Loaded += (_, _) => UpdateStatusBarLayout();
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
            if (IsInsideElement(e.OriginalSource as DependencyObject, BtnInstBarCancel)) return;
            e.Handled = true;
            bool canOpen = (_progressShowsQueue && !CardShown) || _requestQueue.Count > 0;
            if (!canOpen) return;   // в «Программах» список программ уже в карточке справа
            if ((DateTime.Now - closedAt).TotalMilliseconds < 300) return;
            InstPop.IsOpen = !InstPop.IsOpen;
            if (InstPop.IsOpen) RenderInstPop();
        };
    }

    private static bool IsInsideElement(DependencyObject? source, DependencyObject target)
    {
        for (var cur = source; cur != null;)
        {
            if (ReferenceEquals(cur, target)) return true;
            cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    /// <summary>Карточка справа сейчас на экране: очередь программ, открыты «Программы» и правая колонка не скрыта.</summary>
    private bool CardShown => _qCard && PageApps.IsVisible && !PageApps.SideHidden;

    private void CancelAndDisposeQueueTokens()
    {
        lock (_qCancelLock)
        {
            if (_qStopCts != null) { try { _qStopCts.Cancel(); } catch { } try { _qStopCts.Dispose(); } catch { } _qStopCts = null; }
            if (_qSkipCts != null) { try { _qSkipCts.Cancel(); } catch { } try { _qSkipCts.Dispose(); } catch { } _qSkipCts = null; }
        }
    }

    private void DisposeQueueStopCts()
    {
        lock (_qCancelLock)
        {
            if (_qStopCts != null) { try { _qStopCts.Dispose(); } catch { } _qStopCts = null; }
            if (_qSkipCts != null) { try { _qSkipCts.Dispose(); } catch { } _qSkipCts = null; }
        }
    }

    /// <summary>Создаёт токен отмены для текущего элемента очереди (срабатывает и при «Отмена», и при «Пропустить текущую»).</summary>
    private CancellationTokenSource BeginQueueItemToken()
    {
        lock (_qCancelLock)
        {
            if (_qSkipCts != null) { try { _qSkipCts.Dispose(); } catch { } }
            _qSkipCts = new CancellationTokenSource();
            var stopToken = QueueStopToken;
            return stopToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(stopToken, _qSkipCts.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(_qSkipCts.Token);
        }
    }

    private void EndQueueItemToken()
    {
        lock (_qCancelLock)
        {
            if (_qSkipCts != null) { try { _qSkipCts.Dispose(); } catch { } _qSkipCts = null; }
        }
    }

    private bool HasRemainingQueueItemsAfterCurrent() =>
        _q != null && _q.Count > 1 && _q.Any(x => x.State == QState.Wait);

    private void RequestQueueSkipCurrent()
    {
        if (!_qRunning || !_qCanCancelCurrent || _qStop || _qSkippingCurrent || !HasRemainingQueueItemsAfterCurrent()) return;
        _qSkippingCurrent = true;
        lock (_qCancelLock)
        {
            try { _qSkipCts?.Cancel(); } catch (ObjectDisposedException) { }
        }
        BtnInstPopSkip.IsEnabled = false;
        BtnInstPopSkip.Content = "Пропускаю…";
        SyncUpgradeCancelButtons();
        SetStatus("Пропускаю текущую загрузку…", detectError: false);
        RenderInstAll();
    }

    private void RequestQueueStop()
    {
        if (!_qRunning || !_qCanStop || _qStop) return;
        lock (_qCancelLock)
        {
            try { _qStopCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _qSkipCts?.Cancel(); } catch (ObjectDisposedException) { }
        }
        if (_appInstallQueue.IsSessionRunning)
        {
            _appInstallQueue.ClearPending();
            if (_q != null)
            {
                foreach (var it in _q)
                {
                    if (it.State == QState.Wait)
                    {
                        it.State = QState.Cancelled;
                        it.Note = "Отменено";
                    }
                }
            }
            SyncAppInstallCardStates();
        }
        BtnInstBarCancel.IsEnabled = false;
        BtnInstBarCancel.Content = "Отменяю…";
        BtnInstPopSkip.IsEnabled = false;
        BtnInstPopStop.IsEnabled = false;
        BtnInstPopStop.Content = _qCanCancelCurrent ? "Отменяю…" : "Остановлю после текущей";
        SyncUpgradeCancelButtons();
        if (_frView == FrView.Running && _frStopButton != null)
        {
            _frStopButton.IsEnabled = false;
            _frStopButton.Content = "Остановка после текущего действия…";
        }
        SetStatus(_qCanCancelCurrent
            ? "Отменяю текущую операцию…"
            : "Очередь остановится после завершения текущей задачи", detectError: false);
        RenderInstAll();
    }

    /// <summary>Новая очередь (из потока окна) — для любого массового действия: полоска внизу будет всегда.
    /// card — это программы: ещё и карточка в «Программах»; retry — чем повторить для неудавшихся (null — кнопки нет);
    /// canStop — можно ли остановить очередь между шагами (по умолчанию true при более чем одном пункте);
    /// canCancelCurrent — можно ли немедленно отменить текущее скачивание/установку (включает кнопку «Отмена» в нижней панели).</summary>
    private readonly System.Threading.AsyncLocal<int?> _queueOperation = new();
    private void QueueStart(string title, IEnumerable<string> names, Func<List<string>, Task>? retry = null, bool card = false, bool? canStop = null, bool canStopSingle = false, bool canCancelCurrent = false)
    {
        _q = names.Select(n => new QItem { Name = n, State = QState.Wait }).ToList();
        if (_q.Count == 0)
        {
            _q = null;
            _qCanStop = false;
            _qCanCancelCurrent = false;
            _qSkippingCurrent = false;
            _qWasStopped = false;
            _qStepDownloadPercent = null;
            QueueStopToken = CancellationToken.None;
            DisposeQueueStopCts();
            return;
        }
        lock (_qCancelLock)
        {
            if (_qStopCts != null) { try { _qStopCts.Dispose(); } catch { } }
            if (_qSkipCts != null) { try { _qSkipCts.Dispose(); } catch { } _qSkipCts = null; }
            _qStopCts = new CancellationTokenSource();
            QueueStopToken = _qStopCts.Token;
        }
        _qTitle = title; _qRunning = true; _qWasStopped = false;
        _qCanCancelCurrent = canCancelCurrent;
        _qSkippingCurrent = false;
        _qCanStop = canStop ?? (canCancelCurrent || canStopSingle || _q.Count > 1);
        _qDetail = ""; _qStepDownloadPercent = null; _qRetry = retry; _qCard = card; _qGen++;
        _queueOperation.Value = _qGen;
        _qStartedUtc = DateTime.UtcNow;
        _qStepStartedUtc = DateTime.UtcNow;
        _qAvgStepSeconds = _qPaceByTitle.TryGetValue(title, out var learnedPace) ? learnedPace : null;
        _qStepSamples = 0;
        _qBarHidden = false;
        ResetProgressBar();
        if (!card) { InstCard.Visibility = Visibility.Collapsed; _instNowText = null; }
        RenderInstAll();
    }

    /// <summary>Appends newly queued items to the active progress queue without restarting it.</summary>
    private void QueueAppend(IEnumerable<string> names)
    {
        if (!_qRunning || _q == null) return;
        var added = names.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (added.Count == 0) return;
        foreach (var n in added)
            _q.Add(new QItem { Name = n, State = QState.Wait });
        if (_q.Count > 1) _qCanStop = true;
        RenderInstAll();
    }

    /// <summary>Массовое действие целиком: очередь внизу, работа в фоне (Busy), пункт за пунктом.
    /// work — для одного пункта, возвращает успех и причину неудачи. false — не запущено (Merno занят).</summary>
    private Task<bool> QueueRun<T>(string title, string busyText, IList<T> items, Func<T, string> name, Func<T, (bool Ok, string? Note)> work,
                                   List<string>? failed = null, List<string>? incomplete = null) =>
        QueueRun(title, busyText, items, name, (item, _) => work(item), canCancelCurrent: false, failed, incomplete);

    private async Task<bool> QueueRun<T>(string title, string busyText, IList<T> items, Func<T, string> name, Func<T, CancellationToken, (bool Ok, string? Note)> work,
                                         bool canCancelCurrent, List<string>? failed = null, List<string>? incomplete = null)
    {
        if (_busy) { SetStatus("Дождись завершения текущего действия"); return false; }
        QueueStart(title, items.Select(name), canStop: canCancelCurrent || items.Count > 1, canCancelCurrent: canCancelCurrent);
        var stopToken = QueueStopToken;
        var states = new QState[items.Count];
        bool ran = await Busy(busyText, () =>
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (stopToken.IsCancellationRequested || _qStop) break;
                states[i] = QState.Now;
                QueueSet(i, QState.Now);
                using var itemCts = canCancelCurrent ? BeginQueueItemToken() : null;
                try
                {
                    var (ok, note) = work(items[i], itemCts?.Token ?? stopToken);
                    states[i] = ok ? QState.Done : QState.Fail;
                    if (!ok && failed != null) lock (failed) failed.Add(name(items[i]));
                    QueueSet(i, states[i], note);
                }
                catch (OperationCanceledException) when (canCancelCurrent && (itemCts?.IsCancellationRequested == true || stopToken.IsCancellationRequested))
                {
                    states[i] = QState.Cancelled;
                    QueueSet(i, QState.Cancelled, "Отменено");
                    if (stopToken.IsCancellationRequested || _qStop) break;
                }
                catch (Exception ex)
                {
                    states[i] = QState.Fail;
                    if (failed != null) lock (failed) failed.Add(name(items[i]));
                    Log.Warn($"{name(items[i])}: {ex.Message}");
                    QueueSet(i, QState.Fail, ForPerson(ex));
                }
                finally
                {
                    if (canCancelCurrent) EndQueueItemToken();
                }
            }
        });
        if (incomplete != null)
        {
            for (int i = 0; i < items.Count; i++)
                if (states[i] is QState.Wait or QState.Now or QState.Stopped or QState.Cancelled) incomplete.Add(name(items[i]));
        }
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);   // дождаться последних QueueSet
        QueueFinish();
        return ran;
    }

    /// <summary>Один долгий шаг без деления на пункты (драйверы и обновления Windows ставятся одной командой).</summary>
    /// Идёт в фоне, пока можно начать другое — поэтому возвращает номер очереди: если за это время началась новая, её не трогаем.
    private int QueueSingle(string title, string what) { QueueStart(title, new[] { what }, canStop: false); QueueSet(0, QState.Now); return _qGen; }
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
            if (st == QState.Now) { _qDetail = ""; _qStepDownloadPercent = null; _qSkippingCurrent = false; _qStepStartedUtc = at; }
            else if (was == QState.Now && st is QState.Done or QState.Fail or QState.Verifying) RecordQueueStep(at);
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
        if (_q == null)
        {
            _qCanStop = false;
            QueueStopToken = CancellationToken.None;
            DisposeQueueStopCts();
            return;
        }
        bool stoppedNow = _qStop || _q.Any(x => x.State is QState.Stopped or QState.Cancelled);
        _qWasStopped = stoppedNow;
        _qRunning = false; _qCanStop = false; _qCanCancelCurrent = false; _qSkippingCurrent = false; _qDetail = ""; _qStepDownloadPercent = null; _qBarHidden = false;
        QueueStopToken = CancellationToken.None;
        DisposeQueueStopCts();
        if (_qAvgStepSeconds is double avg && _qStepSamples > 0) _qPaceByTitle[_qTitle] = avg;
        foreach (var it in _q)
        {
            if (it.State is QState.Now or QState.Verifying) it.State = stoppedNow ? QState.Stopped : QState.Unverified;
            else if (it.State == QState.Wait) it.State = stoppedNow ? QState.Cancelled : QState.Skipped;
        }
        RenderInstAll();
        // строка внизу гаснет сама через 10 секунд, если ничего нового не началось; карточка остаётся до «Скрыть»
        int gen = _qGen;
        _qBarHideTimer?.Stop();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _qBarHideTimer = t;
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (ReferenceEquals(_qBarHideTimer, t)) _qBarHideTimer = null;
            if (!_isClosed && gen == _qGen && !_qRunning)
            {
                _qBarHidden = true;
                if (_requestQueue.Count == 0) InstPop.IsOpen = false;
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

    private void QueueDownloadPercent(double? pct)
    {
        if (!_qRunning) return;
        double? clamped = pct is double v ? Math.Clamp(v, 0, 100) : null;
        if (_qStepDownloadPercent == clamped) return;
        _qStepDownloadPercent = clamped;
        RenderStatusProgress();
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
        string etaText = StatusProgressMath.FormatEta(eta);
        return etaText.Length == 0 ? text : text + " · " + etaText;
    }

    private void RenderInstAll()
    {
        RenderInstBar(true);
        if (CardShown) RenderInstCard();   // вне раздела карточку не трогаем — пустая работа
        if (InstPop.IsOpen) RenderInstPop();
    }

    // ---------- Общая нижняя полоска: очередь или обычное действие ----------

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
        if (_q != null || _busy) RenderStatusProgress();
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
        bool activityActive = _busy && !queueActive;
        bool queueDone = !queueActive && !activityActive && _q != null && _q.Count > 0 && !_qBarHidden;
        bool pendingRequests = !queueActive && !activityActive && !queueDone && _requestQueue.Count > 0;

        if (queueActive) { _progressShowsQueue = true; RenderQueueBar(); }
        else if (activityActive) { _progressShowsQueue = false; RenderActivityBar(); }
        else if (queueDone) { _progressShowsQueue = true; RenderQueueBar(); }
        else if (pendingRequests) { _progressShowsQueue = false; RenderPendingOnlyBar(); }
        else
        {
            _progressShowsQueue = false;
            InstBar.Visibility = Visibility.Collapsed;
            BtnInstBarCancel.Visibility = Visibility.Collapsed;
            InstProgressBar.Visibility = Visibility.Collapsed;
            InstProgressBar.IsActive = false;
            _progressClock?.Stop();
            if (InstPop.IsOpen) InstPop.IsOpen = false;
            return;
        }

        if (!queueActive) BtnInstBarCancel.Visibility = Visibility.Collapsed;
        InstBar.Visibility = Visibility.Visible;
        InstProgressBar.Visibility = pendingRequests && !_runningRequest && !_drainingQueue
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (!_progressShowsQueue && _requestQueue.Count == 0 && InstPop.IsOpen) InstPop.IsOpen = false;
        bool canList = (_progressShowsQueue && !CardShown) || _requestQueue.Count > 0;
        InstToggle.Visibility = canList ? Visibility.Visible : Visibility.Collapsed;
        InstBar.Cursor = canList ? System.Windows.Input.Cursors.Hand : null;
        InstBar.ToolTip = canList ? "Нажми, чтобы открыть список" : null;

        bool live = queueActive || activityActive;
        if (live)
        {
            if (_progressClock != null && !_progressClock.IsEnabled) _progressClock.Start();
        }
        else _progressClock?.Stop();
    }

    private void RenderPendingOnlyBar()
    {
        InstTitle.Text = "Очередь задач";
        InstCount.Text = "";
        InstCount.Visibility = Visibility.Collapsed;
        InstPercent.Visibility = Visibility.Collapsed;
        InstEta.Text = "";
        InstProgressBar.ClearValue(Control.ForegroundProperty);
        InstProgressBar.IsIndeterminate = _runningRequest || _drainingQueue;
        InstProgressBar.IsActive = false;
        InstProgressBar.GoTo(0, animate: false);
    }

    private void OnProgressClockTick()
    {
        if (!_busy && !_qRunning)
        {
            _progressClock?.Stop();
            return;
        }
        RenderStatusProgress();
        if (InstPop != null && InstPop.IsOpen) RenderInstPop();
    }

    private QueueProgressView BuildQueueProgress()
    {
        var q = _q;
        if (q == null || q.Count == 0) return new QueueProgressView(0, null, 0, 0, 0, -1);

        int processed = 0, failed = 0, waiting = 0, currentIndex = -1, skipped = 0, unverified = 0;
        for (int i = 0; i < q.Count; i++)
        {
            switch (q[i].State)
            {
                case QState.Done: processed++; break;
                case QState.Fail: processed++; failed++; break;
                case QState.Wait or QState.Stopped or QState.Cancelled: waiting++; break;
                case QState.Skipped: skipped++; break;
                case QState.Verifying or QState.Unverified: processed++; unverified++; break;
                case QState.Now: if (currentIndex < 0) currentIndex = i; break;
            }
        }

        double fraction = 0;
        TimeSpan stepElapsed = DateTime.UtcNow - _qStepStartedUtc;
        if (_qRunning && currentIndex >= 0)
        {
            if (_qStepDownloadPercent is double dlPct)
                fraction = Math.Clamp(dlPct / 100.0 * 0.90, 0, 0.90);
            else
                fraction = StatusProgressMath.CurrentFraction(stepElapsed, _qAvgStepSeconds);
        }

        double units = Math.Min(q.Count, processed + fraction);
        double percent = units * 100.0 / q.Count;
        if (_qRunning) percent = Math.Min(99, percent);

        TimeSpan? eta = null;
        if (_qRunning && q.Count == 1 && _qStepDownloadPercent is double singlePct and > 0)
        {
            eta = StatusProgressMath.RemainingByRate(singlePct, 100, stepElapsed);
        }
        else
        {
            double? estimateSeconds = currentIndex >= 0
                ? StatusProgressMath.EffectiveStepSeconds(stepElapsed, _qAvgStepSeconds)
                : _qAvgStepSeconds;
            if (_qRunning && estimateSeconds is > 0)
                eta = StatusProgressMath.RemainingByAverage(Math.Max(0, q.Count - processed - fraction), estimateSeconds);
        }

        return new QueueProgressView(percent, eta, processed, failed, waiting, currentIndex, skipped, unverified);
    }

    private void RenderQueueBar()
    {
        if (_q == null || _q.Count == 0) return;
        var view = BuildQueueProgress();
        int n = _q.Count;
        bool running = _qRunning;
        bool hasDownloadPct = running && _qStepDownloadPercent is >= 0;
        bool estimating = running && _qAvgStepSeconds is not > 0 && !hasDownloadPct;

        InstProgressBar.IsIndeterminate = estimating;
        InstProgressBar.IsActive = running && !estimating;
        InstProgressBar.ClearValue(Control.ForegroundProperty);
        if (!running)
        {
            bool fullSuccess = !_qWasStopped && view.Successful && view.Processed == n;
            InstProgressBar.Foreground = view.Failed > 0 ? B("Bad") : fullSuccess ? B("Accent") : B("Warn");
        }

        InstTitle.Text = _qTitle;
        InstCount.Visibility = running || !CompactStatusBar ? Visibility.Visible : Visibility.Collapsed;
        InstCount.Text = running
            ? $"{(view.CurrentIndex >= 0 ? view.CurrentIndex + 1 : view.Processed)} из {n}"
            : (!_qWasStopped && view.Successful ? $"готово {view.Processed} из {n}" : $"обработано {view.Processed} из {n}");
        InstPercent.Visibility = estimating ? Visibility.Collapsed : Visibility.Visible;
        if (estimating)
        {
            TimeSpan waited = DateTime.UtcNow - _qStartedUtc;
            InstEta.Text = "· " + StatusProgressMath.FormatEtaOrElapsed(null, waited);
            InstProgressBar.GoTo(0, animate: false);
        }
        else
        {
            InstPercent.Text = StatusProgressMath.FormatPercent(view.Percent, running);
            TimeSpan waited = DateTime.UtcNow - _qStartedUtc;
            InstEta.Text = "· " + (running ? StatusProgressMath.FormatEtaOrElapsed(view.Eta, waited) : QueueOutcomeText(view, _qWasStopped));
            InstProgressBar.GoTo(view.Percent, animate: true);
        }

        bool showCancel = running && _qCanCancelCurrent;
        BtnInstBarCancel.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;
        if (showCancel)
        {
            BtnInstBarCancel.Content = _qStop ? "Отменяю…" : "Отмена";
            BtnInstBarCancel.IsEnabled = !_qStop;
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

    private static string QueueOutcomeText(QueueProgressView view, bool wasStopped = false) =>
        (wasStopped || view.Waiting > 0) && view.Failed > 0 ? "остановлено, есть ошибки"
        : (wasStopped || view.Waiting > 0) ? "остановлено"
        : view.Failed > 0 ? "есть ошибки"
        : view.Unverified > 0 ? "результат не подтверждён"
        : view.Skipped > 0 ? "есть пропущенные"
        : "завершено";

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
            etaText = StatusProgressMath.FormatEtaOrElapsed(StatusProgressMath.RemainingByRate(percent, 100, elapsed), elapsed);
        }
        else if (_activityExpectedSeconds is double expected && expected > 0 && elapsed.TotalSeconds <= expected * 1.5)
        {
            // By past duration, cap at 97%. If estimate is clearly exceeded, fall back to indeterminate bar + stopwatch below.
            percent = Math.Min(97, elapsed.TotalSeconds / expected * 100);
            etaText = StatusProgressMath.FormatEtaOrElapsed(TimeSpan.FromSeconds(Math.Max(0, expected - elapsed.TotalSeconds)), elapsed);
        }
        else
        {
            indeterminate = true;
            etaText = StatusProgressMath.FormatEtaOrElapsed(null, elapsed);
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
        if (_q == null || _q.Count == 0 || (!_qRunning && _qBarHidden))
        {
            if (_requestQueue.Count > 0)
            {
                InstPopTitle.Text = string.IsNullOrWhiteSpace(_busyText) ? "Выполняется" : _busyText;
                if (InstBar.ActualWidth > 0) InstPop.HorizontalOffset = InstBar.ActualWidth - InstPopCard.Width;
                TimeSpan elapsed = _activityStartedUtc == default ? TimeSpan.Zero : DateTime.UtcNow - _activityStartedUtc;
                InstPopMeta.Text = _busy ? StatusProgressMath.FormatEtaOrElapsed(null, elapsed) : "сейчас";
                InstPopBar.ClearValue(Control.ForegroundProperty);
                InstPopBar.IsIndeterminate = true;
                InstPopBar.IsActive = false;
                InstPopBar.GoTo(0, animate: false);
                if (_instPopRows.Count > 0 || InstPopList.Children.Count > 0)
                {
                    _instPopRows.Clear();
                    InstPopList.Children.Clear();
                    _instPopGen = -1;
                }
                BtnInstPopSkip.Visibility = Visibility.Collapsed;
                BtnInstPopStop.Visibility = Visibility.Collapsed;
                RenderPendingQueuePopup();
            }
            return;
        }
        var view = BuildQueueProgress();
        InstPopTitle.Text = _qTitle;
        // Align popup right edge with the status progress block so it never overflows the window.
        if (InstBar.ActualWidth > 0) InstPop.HorizontalOffset = InstBar.ActualWidth - InstPopCard.Width;
        if (_qRunning)
        {
            TimeSpan waited = DateTime.UtcNow - _qStartedUtc;
            InstPopMeta.Text = $"{(view.CurrentIndex >= 0 ? view.CurrentIndex + 1 : view.Processed)} из {_q.Count} · {StatusProgressMath.FormatEtaOrElapsed(view.Eta, waited)}";
        }
        else
        {
            InstPopMeta.Text = (!_qWasStopped && view.Successful ? $"готово {view.Processed} из {_q.Count}" : $"обработано {view.Processed} из {_q.Count}") +
                               " · " + QueueOutcomeText(view, _qWasStopped);
        }

        InstPopBar.ClearValue(Control.ForegroundProperty);
        bool hasDownloadPct = _qRunning && _qStepDownloadPercent is >= 0;
        bool estimating = _qRunning && _qAvgStepSeconds is not > 0 && !hasDownloadPct;
        InstPopBar.IsIndeterminate = estimating;
        InstPopBar.IsActive = _qRunning && !estimating;
        if (!_qRunning)
        {
            bool fullSuccess = !_qWasStopped && view.Successful && view.Processed == _q.Count;
            InstPopBar.Foreground = view.Failed > 0 ? B("Bad") : fullSuccess ? B("Accent") : B("Warn");
        }
        InstPopBar.GoTo(estimating ? 0 : view.Percent, animate: !estimating);

        SyncInstPopRows(_q);
        bool canSkip = _qRunning && _qCanCancelCurrent && HasRemainingQueueItemsAfterCurrent() && !_qStop;
        BtnInstPopSkip.Visibility = canSkip ? Visibility.Visible : Visibility.Collapsed;
        if (canSkip)
        {
            BtnInstPopSkip.Content = _qSkippingCurrent ? "Пропускаю…" : "Пропустить текущую";
            BtnInstPopSkip.IsEnabled = !_qSkippingCurrent;
        }
        bool canStop = _qRunning && _qCanStop;
        BtnInstPopStop.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;
        if (canStop)
        {
            BtnInstPopStop.Content = _qCanCancelCurrent
                ? (_qStop ? "Отменяю…" : (_q.Count > 1 ? "Отменить всё" : "Отменить"))
                : (_qStop ? "Остановлю после текущей" : "Остановить после текущей");
            BtnInstPopStop.IsEnabled = !_qStop;
        }
        RenderPendingQueuePopup();
    }

    private void SyncInstPopRows(List<QItem> items)
    {
        if (_instPopGen != _qGen || _instPopRows.Count != items.Count)
        {
            _instPopGen = _qGen;
            _instPopRows.Clear();
            InstPopList.Children.Clear();
            foreach (var it in items)
            {
                var handle = CreateInstPopRow(it);
                _instPopRows.Add(handle);
                InstPopList.Children.Add(handle.Row);
            }
            return;
        }

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var h = _instPopRows[i];
            if (h.State == it.State && string.Equals(h.Name, it.Name, StringComparison.Ordinal) && string.Equals(h.Note, it.Note, StringComparison.Ordinal))
                continue;
            UpdateInstPopRow(h, it);
        }
    }

    private InstPopRowHandle CreateInstPopRow(QItem it)
    {
        var dp = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var ic = new TextBlock { FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Width = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);
        var nameRun = new System.Windows.Documents.Run();
        var tailRun = new System.Windows.Documents.Run { Foreground = B("Sub"), FontWeight = FontWeights.Normal };
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        tb.Inlines.Add(nameRun);
        tb.Inlines.Add(tailRun);
        dp.Children.Add(tb);

        var handle = new InstPopRowHandle
        {
            Row = dp,
            Icon = ic,
            Text = tb,
            NameRun = nameRun,
            TailRun = tailRun
        };
        UpdateInstPopRow(handle, it);
        return handle;
    }

    private void UpdateInstPopRow(InstPopRowHandle h, QItem it)
    {
        var (glyph, brush) = it.State switch
        {
            QState.Done => (Glyph.Check, "Ok"),
            QState.Fail => (Glyph.Warn, "Bad"),
            QState.Stopped or QState.Cancelled or QState.Skipped or QState.Unverified => (Glyph.Warn, "Warn"),
            QState.Now or QState.Verifying => ("\uE895", "Accent"),
            _ => ("\uEA3A", "Sub")
        };
        string tail = QueueStateLabel(it.State);
        h.Icon.Text = glyph;
        h.Icon.Foreground = B(brush);
        h.NameRun.Text = it.Name;
        h.TailRun.Text = ": " + tail;
        h.Text.Foreground = it.State == QState.Now ? B("Text") : B("Sub");
        h.Text.FontWeight = it.State == QState.Now ? FontWeights.SemiBold : FontWeights.Normal;
        h.Text.ToolTip = string.IsNullOrEmpty(it.Note) ? null : it.Note;
        h.State = it.State;
        h.Name = it.Name;
        h.Note = it.Note;
    }

    private static string QueueStateLabel(QState state) => state switch
    {
        QState.Done => "готово", QState.Fail => "не получилось", QState.Now => "сейчас",
        QState.Stopped => "остановлено", QState.Skipped => "пропущено", QState.Cancelled => "отменено",
        QState.Verifying => "проверка версии", QState.Unverified => "результат не подтверждён",
        _ => "в очереди"
    };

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
            wait = _q.Count(x => x.State is not (QState.Done or QState.Fail or QState.Now)), idx = _q.FindIndex(x => x.State == QState.Now);

        var card = SummarizeQueueCard(_qTitle, _qRunning, done, fails, wait, idx, NowLine(),
            _q.Where(x => x.State == QState.Fail).Select(x => x.Name).ToList(),
            _q.Where(x => x.State is not (QState.Done or QState.Fail or QState.Now)).Select(x => x.Name).ToList());
        var view = BuildQueueProgress();

        var head = new DockPanel();
        string cardCount = _qRunning
            ? $"{(idx >= 0 ? idx + 1 : view.Processed)} из {n}"
            : (view.Successful ? $"готово {view.Processed} из {n}" : $"обработано {view.Processed} из {n}");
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
            if (_qCanCancelCurrent && HasRemainingQueueItemsAfterCurrent() && !_qStop)
            {
                var skip = new Button { Content = _qSkippingCurrent ? "Пропускаю…" : "Пропустить текущую", Style = (Style)FindResource("GhostCompact"), IsEnabled = !_qSkippingCurrent, Margin = new Thickness(0, 0, 8, 4) };
                skip.Click += (_, _) => RequestQueueSkipCurrent();
                btns.Children.Add(skip);
            }
            if (_qCanStop)
            {
                string stopLabel = _qCanCancelCurrent
                    ? (_qStop ? "Отменяю…" : (_q.Count > 1 ? "Отменить всё" : "Отменить"))
                    : (_qStop ? "Остановлю после текущей" : "Остановить после текущей");
                var stop = new Button { Content = stopLabel, Style = (Style)FindResource("ActionNeutral"), IsEnabled = !_qStop, Margin = new Thickness(0, 0, 8, 4) };
                stop.Click += (_, _) => RequestQueueStop();
                btns.Children.Add(stop);
            }
        }
        else
        {
            var failed = _q.Where(x => x.State is QState.Fail or QState.Wait or QState.Stopped or QState.Cancelled or QState.Skipped).Select(x => x.Name).ToList();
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
            QState.Done => (Glyph.Check, "Ok"),
            QState.Fail => (Glyph.Warn, "Bad"),
            QState.Stopped or QState.Cancelled or QState.Skipped or QState.Unverified => (Glyph.Warn, "Warn"),
            QState.Now or QState.Verifying => ("", "Accent"),
            _ => ("", "Sub")
        };
        var ic = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B(brush), Width = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(ic, Dock.Left); dp.Children.Add(ic);
        string tail = QueueStateLabel(it.State);
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                                 Foreground = it.State == QState.Now ? B("Text") : B("Sub"), FontWeight = it.State == QState.Now ? FontWeights.SemiBold : FontWeights.Normal,
                                 ToolTip = string.IsNullOrEmpty(it.Note) ? null : it.Note };
        tb.Inlines.Add(new System.Windows.Documents.Run(it.Name));
        tb.Inlines.Add(new System.Windows.Documents.Run(": " + tail) { Foreground = B("Sub"), FontWeight = FontWeights.Normal });
        dp.Children.Add(tb);
        return dp;
    }
}
