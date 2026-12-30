namespace AdminConsoleFor1C.Core.Administration;

public enum OverviewHealthLevel
{
    Healthy = 0,
    Warning = 1,
    Critical = 2
}

public enum OverviewTargetKind
{
    Clusters = 0,
    Infobases = 1,
    BackupsJobs = 2,
    BackupsBases = 3,
    BackupsHistory = 4,
    Sessions = 5,
    SessionsBlocked = 6,
    Licenses = 7,
    Agents = 8,
    Processes = 9
}

public sealed record OverviewAttentionItem(
    OverviewHealthLevel Level,
    TableCellTone Tone,
    string Title,
    string SectionLabel,
    string ActionLabel,
    OverviewTargetKind Target)
{
    public string AccessibleActionName => $"{ActionLabel}: {Title}";
}

public sealed record OverviewCardSummary(
    string BadgeText,
    TableCellTone BadgeTone,
    string HeadlineText,
    string DescriptionText,
    string FooterText);

public sealed record OverviewHealthInput
{
    public int TotalServers { get; init; }
    public int ConnectedServers { get; init; }
    public int ServerErrorCount { get; init; }
    public int ServerWarningCount { get; init; }
    public int ClusterCount { get; init; }
    public int InfobaseCount { get; init; }

    public bool HasLocalServicesLoaded { get; init; }
    public int LocalServiceCount { get; init; }
    public int RunningLocalServiceCount { get; init; }

    public int BackupJobsCount { get; init; }
    public int EnabledBackupJobsCount { get; init; }
    public int BackedUp24hCount { get; init; }
    public int FailedBackupsAttentionCount { get; init; }
    public int UnsyncedScheduledJobsCount { get; init; }
    public string TotalBackupArchiveSizeText { get; init; } = "0 Б";
    public string? NextScheduledBackupText { get; init; }

    public int ActiveSessionCount { get; init; }
    public int BlockedSessionCount { get; init; }
    public int DesignerSessionCount { get; init; }
    public int HibernateSessionCount { get; init; }
    public int LocalProcessCount { get; init; }
    public string? LocalProcessRamText { get; init; }

    public bool HasLicensesLoaded { get; init; }
    public bool LicenseHasKnownSeats { get; init; }
    public int LicenseTotalKnownSeats { get; init; }
    public int LicenseOccupiedCount { get; init; }
    public int LicenseRemainingKnownSeats { get; init; }
    public int LicensePoolCount { get; init; }
    public int LicenseSoftCount { get; init; }
    public int LicenseHaspCount { get; init; }
    public int LicenseExpiredCount { get; init; }
    public int LicenseExpiringSoonCount { get; init; }

    public bool IsLoadingAny { get; init; }
}

public sealed record OverviewHealthSnapshot(
    OverviewHealthLevel Level,
    string HeroTitle,
    string HeroSubtitle,
    string PrimaryStatValue,
    string PrimaryStatLabel,
    string SecondaryStatValue,
    string SecondaryStatLabel,
    bool IsEmptyOnboarding,
    IReadOnlyList<OverviewAttentionItem> AttentionItems,
    OverviewCardSummary ServersCard,
    OverviewCardSummary BackupsCard,
    OverviewCardSummary SessionsCard,
    OverviewCardSummary LicensesCard);

public static class OverviewHealthEvaluator
{
    public static OverviewHealthSnapshot Evaluate(OverviewHealthInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var items = new List<OverviewAttentionItem>();

        if (input.ServerErrorCount > 0)
        {
            var title = input.ServerErrorCount == 1
                ? "Нет связи с 1 сервером 1С"
                : $"Нет связи с {input.ServerErrorCount} серверами 1С";
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Critical,
                TableCellTone.Critical,
                title,
                "Кластеры",
                "Проверить",
                OverviewTargetKind.Clusters));
        }

        if (input.FailedBackupsAttentionCount > 0)
        {
            var title = input.FailedBackupsAttentionCount == 1
                ? "Последнее резервное копирование завершилось с ошибкой"
                : $"Ошибки резервного копирования: {FormatCount(input.FailedBackupsAttentionCount, "база", "базы", "баз")}";
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Critical,
                TableCellTone.Critical,
                title,
                "Резервные копии",
                "Проверить",
                OverviewTargetKind.BackupsHistory));
        }

        if (input.LicenseExpiredCount > 0)
        {
            var title = input.LicenseExpiredCount == 1
                ? "Обнаружена истёкшая или неисправная лицензия"
                : $"Истёкшие или неисправные лицензии: {input.LicenseExpiredCount}";
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Critical,
                TableCellTone.Critical,
                title,
                "Лицензии",
                "Открыть",
                OverviewTargetKind.Licenses));
        }

        if (input.UnsyncedScheduledJobsCount > 0)
        {
            var title = input.UnsyncedScheduledJobsCount == 1
                ? "1 задание бэкапа требует синхронизации с Планировщиком"
                : $"Задания бэкапов требуют синхронизации с Планировщиком ({input.UnsyncedScheduledJobsCount})";
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Warning,
                TableCellTone.Attention,
                title,
                "Резервные копии",
                "Открыть",
                OverviewTargetKind.BackupsJobs));
        }

        if (input.LicenseExpiringSoonCount > 0)
        {
            var title = input.LicenseExpiringSoonCount == 1
                ? "Срок действия 1 лицензии скоро истекает"
                : $"Срок действия лицензий скоро истекает ({input.LicenseExpiringSoonCount})";
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Warning,
                TableCellTone.Attention,
                title,
                "Лицензии",
                "Открыть",
                OverviewTargetKind.Licenses));
        }

        if (input.BlockedSessionCount > 0)
        {
            var title = $"Есть сеансы с ожиданием на блокировках ({input.BlockedSessionCount})";
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Warning,
                TableCellTone.Attention,
                title,
                "Сеансы",
                "Показать",
                OverviewTargetKind.SessionsBlocked));
        }

        if (input.InfobaseCount > 0 && input.BackupJobsCount == 0 && input.BackedUp24hCount == 0)
        {
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Warning,
                TableCellTone.Attention,
                "Для подключённых баз ещё не настроено расписание резервных копий",
                "Резервные копии",
                "Настроить",
                OverviewTargetKind.BackupsJobs));
        }

        if (input.ConnectedServers == 0 && input.HasLocalServicesLoaded && input.LocalServiceCount > 0 && input.RunningLocalServiceCount == 0)
        {
            items.Add(new OverviewAttentionItem(
                OverviewHealthLevel.Warning,
                TableCellTone.Attention,
                "Все локальные службы 1С на этом компьютере остановлены",
                "Службы",
                "Открыть",
                OverviewTargetKind.Agents));
        }

        var level = items.Any(static i => i.Level == OverviewHealthLevel.Critical)
            ? OverviewHealthLevel.Critical
            : items.Any(static i => i.Level == OverviewHealthLevel.Warning)
                ? OverviewHealthLevel.Warning
                : OverviewHealthLevel.Healthy;

        var isEmptyOnboarding = !input.IsLoadingAny
            && input.TotalServers == 0
            && input.HasLocalServicesLoaded
            && input.LocalServiceCount == 0
            && input.BackupJobsCount == 0;

        string heroTitle;
        string heroSubtitle;
        if (isEmptyOnboarding)
        {
            heroTitle = "Подключите первый сервер 1С";
            heroSubtitle = "Локальные службы 1С не найдены · добавьте удалённый сервер или укажите каталог платформы в настройках";
        }
        else if (items.Count == 0)
        {
            heroTitle = input.IsLoadingAny && input.TotalServers == 0 && !input.HasLocalServicesLoaded
                ? "Проверяем состояние серверов 1С…"
                : "Всё работает штатно";
            heroSubtitle = BuildSummarySubtitle(input);
        }
        else if (items.Count == 1)
        {
            heroTitle = level == OverviewHealthLevel.Critical
                ? "Требует внимания 1 проблема"
                : "Почти всё спокойно - есть 1 замечание";
            heroSubtitle = BuildSummarySubtitle(input);
        }
        else
        {
            var prefix = level == OverviewHealthLevel.Critical ? "Требуют внимания" : "Почти всё спокойно - требуют внимания";
            heroTitle = $"{prefix} {FormatCount(items.Count, "пункт", "пункта", "пунктов")}";
            heroSubtitle = BuildSummarySubtitle(input);
        }

        var primaryStatVal = input.TotalServers > 0
            ? $"{input.ConnectedServers} / {input.TotalServers}"
            : input.LocalServiceCount > 0
                ? $"{input.RunningLocalServiceCount} / {input.LocalServiceCount}"
                : "0";
        var primaryStatLbl = input.TotalServers > 0 ? "серверов в сети" : "локальных служб";

        var secondaryStatVal = input.LicenseHasKnownSeats
            ? input.LicenseRemainingKnownSeats.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : input.InfobaseCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var secondaryStatLbl = input.LicenseHasKnownSeats ? "свободно лицензий" : "информационных баз";

        return new OverviewHealthSnapshot(
            level,
            heroTitle,
            heroSubtitle,
            primaryStatVal,
            primaryStatLbl,
            secondaryStatVal,
            secondaryStatLbl,
            isEmptyOnboarding,
            items,
            BuildServersCard(input),
            BuildBackupsCard(input),
            BuildSessionsCard(input),
            BuildLicensesCard(input));
    }

    private static string BuildSummarySubtitle(OverviewHealthInput input)
    {
        var parts = new List<string>();
        if (input.TotalServers > 0)
            parts.Add($"Подключено серверов: {input.ConnectedServers} из {input.TotalServers}");
        else if (input.LocalServiceCount > 0)
            parts.Add($"Локальных служб: {input.RunningLocalServiceCount} из {input.LocalServiceCount}");

        if (input.InfobaseCount > 0)
            parts.Add($"баз: {input.InfobaseCount}");
        if (input.ActiveSessionCount > 0)
            parts.Add($"активных сеансов: {input.ActiveSessionCount}");

        return parts.Count > 0
            ? string.Join(" · ", parts)
            : "Добавьте сервер 1С или обновите состояние локальных служб";
    }

    private static OverviewCardSummary BuildServersCard(OverviewHealthInput input)
    {
        if (input.TotalServers == 0 && input.LocalServiceCount == 0)
        {
            return new OverviewCardSummary(
                input.IsLoadingAny ? "Проверка…" : "Не настроено",
                TableCellTone.Neutral,
                "Серверы 1С пока не подключены",
                "Добавьте локальный или удалённый сервер 1С для управления кластерами и базами.",
                "Нажмите «Подключить сервер» выше");
        }

        var hasErr = input.ServerErrorCount > 0;
        var allLocalStopped = input.ConnectedServers == 0 && input.LocalServiceCount > 0 && input.RunningLocalServiceCount == 0;
        var badgeText = hasErr
            ? $"{input.ServerErrorCount} без связи"
            : allLocalStopped
                ? "Остановлены"
                : input.ServerWarningCount > 0
                    ? "Замечания"
                    : "В норме";
        var badgeTone = hasErr
            ? TableCellTone.Critical
            : allLocalStopped || input.ServerWarningCount > 0
                ? TableCellTone.Attention
                : TableCellTone.Success;

        var headline = input.TotalServers > 0
            ? $"{input.ConnectedServers} из {input.TotalServers} серверов в сети"
            : $"Работает служб: {input.RunningLocalServiceCount} из {input.LocalServiceCount}";

        var desc = input.HasLocalServicesLoaded && input.LocalServiceCount > 0
            ? $"Локальных служб 1С на этом ПК: запущено {input.RunningLocalServiceCount} из {input.LocalServiceCount}."
            : "Локальные службы 1С на этом компьютере не установлены.";

        var footer = input.ClusterCount > 0 || input.InfobaseCount > 0
            ? $"Кластеров: {input.ClusterCount} · баз: {input.InfobaseCount}"
            : "Переход к кластерам и службам";

        return new OverviewCardSummary(badgeText, badgeTone, headline, desc, footer);
    }

    private static OverviewCardSummary BuildBackupsCard(OverviewHealthInput input)
    {
        var hasErr = input.FailedBackupsAttentionCount > 0;
        var hasWarn = input.UnsyncedScheduledJobsCount > 0 || (input.InfobaseCount > 0 && input.BackupJobsCount == 0 && input.BackedUp24hCount == 0);
        var badgeText = hasErr
            ? FormatCount(input.FailedBackupsAttentionCount, "ошибка", "ошибки", "ошибок")
            : hasWarn
                ? "Внимание"
                : input.BackupJobsCount > 0 || input.BackedUp24hCount > 0
                    ? "В норме"
                    : "Не настроено";
        var badgeTone = hasErr
            ? TableCellTone.Critical
            : hasWarn
                ? TableCellTone.Attention
                : input.BackupJobsCount > 0 || input.BackedUp24hCount > 0
                    ? TableCellTone.Success
                    : TableCellTone.Neutral;

        var headline = input.BackedUp24hCount > 0
            ? $"{FormatCount(input.BackedUp24hCount, "копия", "копии", "копий")} за последние 24 ч"
            : input.BackupJobsCount > 0
                ? $"Настроено {FormatCount(input.BackupJobsCount, "задание", "задания", "заданий")}"
                : "Задания пока не созданы";

        var desc = input.BackupJobsCount > 0
            ? string.IsNullOrWhiteSpace(input.NextScheduledBackupText)
                ? $"Активных заданий по расписанию: {input.EnabledBackupJobsCount} из {input.BackupJobsCount}."
                : $"Активных заданий: {input.EnabledBackupJobsCount}. Следующий запуск: {input.NextScheduledBackupText}."
            : "Создайте ночное задание SQL или .dt с автоматической проверкой и ротацией.";

        var footer = $"Объём архива в журнале: {input.TotalBackupArchiveSizeText}";
        return new OverviewCardSummary(badgeText, badgeTone, headline, desc, footer);
    }

    private static OverviewCardSummary BuildSessionsCard(OverviewHealthInput input)
    {
        var hasBlocked = input.BlockedSessionCount > 0;
        var badgeText = hasBlocked ? FormatCount(input.BlockedSessionCount, "блокировка", "блокировки", "блокировок") : "Спокойно";
        var badgeTone = hasBlocked ? TableCellTone.Attention : TableCellTone.Success;

        var ramSuffix = !string.IsNullOrWhiteSpace(input.LocalProcessRamText)
            ? $" · RAM {input.LocalProcessRamText}"
            : string.Empty;
        var headline = $"{FormatCount(input.ActiveSessionCount, "активный сеанс", "активных сеанса", "активных сеансов")}{ramSuffix}";

        var details = new List<string>();
        if (input.DesignerSessionCount > 0)
            details.Add($"конфигураторов: {input.DesignerSessionCount}");
        if (input.BlockedSessionCount > 0)
            details.Add($"ожидают блокировок: {input.BlockedSessionCount}");
        if (input.HibernateSessionCount > 0)
            details.Add($"спящих: {input.HibernateSessionCount}");

        var desc = details.Count > 0
            ? $"Сейчас открыто: {string.Join(", ", details)}."
            : input.ActiveSessionCount > 0
                ? "Блокировок и зависших ожиданий не обнаружено."
                : "Активных пользовательских сеансов на подключённых серверах нет.";

        var footer = input.LocalProcessCount > 0
            ? $"Процессов 1С на этом ПК: {input.LocalProcessCount}"
            : "Мониторинг пользователей и блокировок";

        return new OverviewCardSummary(badgeText, badgeTone, headline, desc, footer);
    }

    private static OverviewCardSummary BuildLicensesCard(OverviewHealthInput input)
    {
        var hasCrit = input.LicenseExpiredCount > 0;
        var hasWarn = input.LicenseExpiringSoonCount > 0;
        var badgeText = hasCrit
            ? $"{input.LicenseExpiredCount} истекло"
            : hasWarn
                ? $"{input.LicenseExpiringSoonCount} истекает"
                : input.HasLicensesLoaded || input.LicensePoolCount > 0
                    ? "В норме"
                    : "Проверка…";
        var badgeTone = hasCrit
            ? TableCellTone.Critical
            : hasWarn
                ? TableCellTone.Attention
                : input.HasLicensesLoaded || input.LicensePoolCount > 0
                    ? TableCellTone.Success
                    : TableCellTone.Neutral;

        var headline = input.LicenseHasKnownSeats
            ? $"Свободно {input.LicenseRemainingKnownSeats} из {input.LicenseTotalKnownSeats} мест"
            : input.LicensePoolCount > 0
                ? $"Обнаружено лицензий и ключей: {input.LicensePoolCount}"
                : "Лицензии не обнаружены";

        var desc = input.LicensePoolCount > 0
            ? $"Занято клиентских мест: {input.LicenseOccupiedCount}. Программных: {input.LicenseSoftCount}, аппаратных HASP: {input.LicenseHaspCount}."
            : "Здесь отображаются локальные программные файлы, ключи HASP и лицензии кластеров.";

        var footer = hasCrit || hasWarn
            ? "Требуется проверка сроков действия"
            : input.LicenseOccupiedCount > 0
                ? $"Всего занято сеансами: {input.LicenseOccupiedCount}"
                : "Свободные и занятые ключи";

        return new OverviewCardSummary(badgeText, badgeTone, headline, desc, footer);
    }

    public static string FormatCount(int count, string one, string few, string many)
    {
        var abs = Math.Abs(count) % 100;
        var last = abs % 10;
        var word = abs is >= 11 and <= 19
            ? many
            : last == 1
                ? one
                : last is >= 2 and <= 4
                    ? few
                    : many;
        return $"{count} {word}";
    }
}
