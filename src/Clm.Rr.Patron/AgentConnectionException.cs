namespace Clm.Rr.Patron;

internal sealed class AgentConnectionException(string message, bool requestSent, string diagnostic, Exception inner)
    : IOException(message, inner)
{
    public bool RequestSent { get; } = requestSent;
    public string Diagnostic { get; } = diagnostic;
}
