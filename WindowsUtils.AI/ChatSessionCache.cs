namespace WindowsUtils.AI;

/// <summary>Reuses a chat session while the agent options stay unchanged.</summary>
public sealed class ChatSessionCache
{
    private ChatSession? _session;
    private ChatAgentOptions? _options;

    public ChatSession GetOrCreate(ChatAgentOptions options)
    {
        if (_session is not null && _options == options)
            return _session;

        var session = ChatSession.Create(options);
        _session = session;
        _options = options;
        return session;
    }

    /// <summary>Clears only the conversation, retaining the session and its cached options.</summary>
    public void Reset() => _session?.Reset();

    public void Clear()
    {
        _session = null;
        _options = null;
    }
}
