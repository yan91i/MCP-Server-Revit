using Autodesk.Revit.DB;

namespace RevitMcp;

/// <summary>
/// Collects warnings (deleted so no modal dialog blocks the MCP call) and turns errors into a rollback.
/// Without this, a Revit warning dialog would freeze the request until timeout.
/// </summary>
internal sealed class McpFailures : IFailuresPreprocessor
{
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();

    public FailureProcessingResult PreprocessFailures(FailuresAccessor a)
    {
        foreach (var f in a.GetFailureMessages())
        {
            if (f.GetSeverity() == FailureSeverity.Warning)
            {
                Warnings.Add(f.GetDescriptionText());
                a.DeleteWarning(f);
            }
            else Errors.Add($"{f.GetSeverity()}: {f.GetDescriptionText()}");
        }
        return Errors.Count > 0 ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
    }
}

internal static class Tx
{
    public static (T result, List<string> warnings) Run<T>(Document d, string name, Func<T> work)
    {
        using var tx = new Transaction(d, name);
        var failures = new McpFailures();
        var options = tx.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(failures);
        options.SetClearAfterRollback(true);
        tx.SetFailureHandlingOptions(options);
        tx.Start();
        T result;
        try { result = work(); }
        catch
        {
            if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack();
            throw;
        }
        var status = tx.Commit();
        if (status != TransactionStatus.Committed)
            throw new InvalidOperationException($"'{name}' was {status}. {string.Join("; ", failures.Errors)}");
        return (result, failures.Warnings);
    }

    /// <summary>Wraps one or more transactions; dry_run rolls the whole group back.</summary>
    public static object Group(Document d, string name, bool dryRun, Func<object> work)
    {
        if (d.IsReadOnly) throw new InvalidOperationException("Document is read-only");
        if (d.IsModifiable) throw new InvalidOperationException("Document already has an open transaction (finish the current Revit edit first)");
        using var group = new TransactionGroup(d, name);
        group.Start();
        try
        {
            var result = work();
            if (dryRun) group.RollBack(); else group.Assimilate();
            return result;
        }
        catch
        {
            if (group.HasStarted() && !group.HasEnded()) group.RollBack();
            throw;
        }
    }
}
