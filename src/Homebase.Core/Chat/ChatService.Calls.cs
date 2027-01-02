using Homebase.Core.Accounts;
using Homebase.Core.Calls;

namespace Homebase.Core.Chat;

/// <summary>Calls in a conversation (docs/calls.md, In Chat): who can join one, what it's called, and that one has started.</summary>
public sealed partial class ChatService
{
    /// <summary>What a call's message says, for an app that shows it as any other.</summary>
    internal const string CallText = "Started a call";

    /// <summary>What the call in a conversation is called to whoever is on it, once it's sure they're in the conversation.</summary>
    public string CallTitle(ChatCaller caller, string id)
    {
        using var connection = Store().Open();
        var (row, standing) = Reach(connection, null, caller, id);
        if (standing != Standing.Member) throw new LibraryException("Join the channel to join its calls.", "forbidden");
        if (row.Archived) throw Archived();
        if (row.Kind == Channel) return $"#{row.Name}";
        var directory = Everybody();
        var state = StateOf(connection, null, caller.Id, row, directory);
        if (state is not (null or DirectOpen))
        {
            RequireWritable(state);
            throw new LibraryException("You can call each other once the message is accepted.", "forbidden");
        }
        var names = (PeopleOf(connection, [row.Id]).GetValueOrDefault(row.Id) ?? []).Select(person => Person(connection, directory, person).Name).ToList();
        return names.Count switch
        {
            0 => "Call",
            1 => names[0],
            _ => $"{string.Join(", ", names[..^1])} and {names[^1]}",
        };
    }

    /// <summary>Says in the conversation that somebody has started a call there.</summary>
    public void CallStarted(ChatCaller caller, string id) => Post(caller, id, CallText, null, call: true);

    /// <summary>The call in a conversation has started, ended, or has somebody more or fewer on it: whoever sees it reads their list again.</summary>
    public void CallChanged(string id)
    {
        if (host.RootPath is not { } root || !File.Exists(Path.Combine(root, ChatStore.DirectoryName, ChatStore.DatabaseName))) return;
        using (var connection = new ChatStore(root).Open()) Change(connection, null, id, null, "call");
        Changed();
    }

    /// <summary>How many are on the call there, for a conversation the person is in.</summary>
    private int OnCall(string id, bool joined) => joined ? calls?.Count(CallPlace.Chat + id) ?? 0 : 0;
}
