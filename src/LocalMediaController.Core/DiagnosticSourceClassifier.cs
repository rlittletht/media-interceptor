namespace LocalMediaController.Core;

public static class DiagnosticSourceClassifier
{
    public static string Normalize(string source)
    {
        return source switch
        {
            "KeyboardHookLifecycle" or "AutoHookLifecycle" => "HookLifecycle",
            _ => source
        };
    }

    public static bool IsLifecycleOperational(string source)
    {
        var normalized = Normalize(source);
        return normalized == "HookLifecycle" || normalized == "InterceptionEligibility";
    }
}
