// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

namespace Merno;

/// <summary>
/// Чистый расчёт хода и оставшегося времени для нижней строки состояния.
/// Без WPF и таймеров — чтобы секунды, границы и округление можно было проверить тестами.
/// </summary>
internal static class StatusProgressMath
{
    // Текущий пункт очереди не получает всю свою долю заранее: иначе полоса
    // доходила бы до 100 %, пока последняя программа ещё ставится.
    internal const double CurrentStepMaxFraction = 0.85;

    /// <summary>
    /// Ожидаемая длительность текущего пункта. Если он уже идёт дольше привычного,
    /// не притворяемся, что осталось меньше секунды: мягко увеличиваем оценку до фактического времени.
    /// </summary>
    internal static double? EffectiveStepSeconds(TimeSpan sinceStepStart, double? averageStepSeconds)
    {
        if (averageStepSeconds is not > 0 || double.IsNaN(averageStepSeconds.Value) || double.IsInfinity(averageStepSeconds.Value))
            return null;
        if (sinceStepStart <= TimeSpan.Zero) return averageStepSeconds.Value;
        return Math.Max(averageStepSeconds.Value, sinceStepStart.TotalSeconds);
    }

    /// <summary>Доля текущего пункта по среднему времени одного пункта. Без оценки — 0.</summary>
    internal static double CurrentFraction(TimeSpan sinceStepStart, double? averageStepSeconds)
    {
        double? effective = EffectiveStepSeconds(sinceStepStart, averageStepSeconds);
        if (effective == null) return 0;
        if (sinceStepStart <= TimeSpan.Zero) return 0;
        return Math.Clamp(sinceStepStart.TotalSeconds / effective.Value, 0, CurrentStepMaxFraction);
    }

    /// <summary>Сглаженное среднее: новые пункты меняют прогноз постепенно, а не рывком.</summary>
    internal static double? BlendAverage(double? previous, double sample)
    {
        if (double.IsNaN(sample) || double.IsInfinity(sample) || sample <= 0) return previous;
        if (previous is not > 0 || double.IsNaN(previous.Value) || double.IsInfinity(previous.Value)) return sample;
        return previous.Value * 0.65 + sample * 0.35;
    }

    /// <summary>Остаток по средней длительности пункта. Ноль оставшихся пунктов — «почти готово».</summary>
    internal static TimeSpan? RemainingByAverage(double unitsLeft, double? averageStepSeconds)
    {
        if (averageStepSeconds is not > 0 || double.IsNaN(averageStepSeconds.Value) || double.IsInfinity(averageStepSeconds.Value))
            return null;
        if (double.IsNaN(unitsLeft) || unitsLeft <= 0) return TimeSpan.Zero;
        double seconds = unitsLeft * averageStepSeconds.Value;
        if (double.IsInfinity(seconds) || seconds > TimeSpan.MaxValue.TotalSeconds) return null;
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Остаток по уже пройденной доле: elapsed / done × (total − done).</summary>
    internal static TimeSpan? RemainingByRate(double done, double total, TimeSpan elapsed)
    {
        if (double.IsNaN(done) || double.IsNaN(total) || total <= 0 || done <= 0 || elapsed <= TimeSpan.Zero)
            return null;
        if (done >= total) return TimeSpan.Zero;
        double seconds = elapsed.TotalSeconds * (total - done) / done;
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return null;
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Целый процент для пилюли в строке состояния. До завершения 100 % не показываем.</summary>
    internal static string FormatPercent(double percent, bool running)
    {
        if (double.IsNaN(percent)) return running ? "0\u00A0%" : "";
        int value = (int)Math.Round(Math.Clamp(percent, 0, 100), MidpointRounding.AwayFromZero);
        if (running) value = Math.Min(99, value);
        return $"{value}\u00A0%";
    }

    /// <summary>Секундомер для задач, у которых пока нет числовой оценки: 0:42, 12:05, 1:02:09.</summary>
    internal static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        long total = (long)elapsed.TotalSeconds;
        long hours = total / 3600;
        long minutes = total % 3600 / 60;
        long seconds = total % 60;
        return hours > 0 ? $"{hours}:{minutes:00}:{seconds:00}" : $"{minutes}:{seconds:00}";
    }

    /// <summary>Human-readable ETA, or empty string when no estimate is available.</summary>
    internal static string FormatEta(TimeSpan? eta)
    {
        if (eta == null) return "";
        double seconds = eta.Value.TotalSeconds;
        if (double.IsNaN(seconds) || seconds < 0 || double.IsInfinity(seconds)) return "";
        if (seconds <= 5) return "почти готово";

        // 5-second step avoids digit jitter on each timer tick.
        long rounded = (long)Math.Ceiling(seconds / 5.0) * 5;
        if (rounded < 60) return $"осталось ~{rounded} с";

        if (rounded < 3600)
        {
            long minutes = rounded / 60;
            long rest = rounded % 60;
            if (minutes < 10 && rest > 0) return $"осталось ~{minutes} мин {rest} с";
            if (rest >= 30 && minutes >= 10) minutes++;
            if (minutes >= 60) return "осталось ~1 ч";
            return $"осталось ~{minutes} мин";
        }

        if (rounded < 86_400)
        {
            long hours = rounded / 3600;
            long minutes = (rounded % 3600 + 30) / 60;
            if (minutes == 60) { hours++; minutes = 0; }
            if (hours >= 10 || minutes == 0) return $"осталось ~{hours} ч";
            return $"осталось ~{hours} ч {minutes} мин";
        }

        long days = rounded / 86_400;
        return days == 1 ? "осталось ~1 день" : $"осталось ~{days} дн.";
    }

    /// <summary>Returns formatted ETA when available, otherwise an elapsed stopwatch string ("идёт 0:07").</summary>
    internal static string FormatEtaOrElapsed(TimeSpan? eta, TimeSpan elapsed)
    {
        string formatted = FormatEta(eta);
        return formatted.Length > 0 ? formatted : $"идёт {FormatElapsed(elapsed)}";
    }
}
