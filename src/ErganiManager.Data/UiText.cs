namespace ErganiManager.Data;

/// <summary>
/// Lets the lower layers (Data, Core, ErganiApi) produce messages that the user will read
/// without depending on the UI project. Write the English text as the key:
/// <c>UiText.T("Username is required.")</c> or <c>UiText.F("User {0} not found.", id)</c>.
/// The UI configures <see cref="Initialize(Func{string, string})"/> at start-up with the active-language lookup
/// (keys are stored as <c>Core.&lt;English text&gt;</c> in the language files).
/// Until then — and for any text with no translation — the English text is returned.
/// </summary>
public static class UiText
{
    private static Func<string, string> _translator = static s => s;

    /// <summary>
    /// Configures the application-wide translator once during startup.
    /// Keeping the delegate private prevents unrelated code from replacing it.
    /// </summary>
    public static void Initialize(Func<string, string> translator) =>
        _translator = translator ?? throw new ArgumentNullException(nameof(translator));

    public static string T(string english) => _translator(english);

    public static string F(string english, params object?[] args)
    {
        var template = _translator(english);
        try { return string.Format(template, args); }
        catch (FormatException) { return string.Format(english, args); }
    }
}
