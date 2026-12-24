namespace Clm.Rr.Patron;

internal sealed class AgentConnectionException(string message, bool requestSent, Exception inner)
    : IOException(message, inner)
{
    public bool RequestSent { get; } = requestSent;
}
