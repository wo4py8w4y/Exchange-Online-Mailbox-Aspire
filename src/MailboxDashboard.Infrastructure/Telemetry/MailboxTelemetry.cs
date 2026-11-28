using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MailboxDashboard.Infrastructure.Telemetry;

public static class MailboxTelemetry
{
    public const string ServiceName = "MailboxDashboard.Collector";

    public static readonly ActivitySource ActivitySource = new(ServiceName, "1.0.0");
    public static readonly Meter Meter = new(ServiceName, "1.0.0");

    public static readonly Counter<long> CollectionRunsTotal = Meter.CreateCounter<long>(
        "mailbox_dashboard.collection.runs",
        unit: "{run}",
        description: "Total mailbox collection runs executed.");

    public static readonly Histogram<double> CollectionDurationSeconds = Meter.CreateHistogram<double>(
        "mailbox_dashboard.collection.duration",
        unit: "s",
        description: "Duration of mailbox collection runs in seconds.");

    public static readonly Counter<long> MailboxesCollectedTotal = Meter.CreateCounter<long>(
        "mailbox_dashboard.mailboxes.collected",
        unit: "{mailbox}",
        description: "Total mailbox records processed across collection runs.");

    public static readonly Counter<long> AlertTransitionsTotal = Meter.CreateCounter<long>(
        "mailbox_dashboard.alerts.transitions",
        unit: "{transition}",
        description: "Total threshold alert severity transitions detected.");
}
