using System.Collections.Concurrent;

namespace Jondo.Unity.Server.Network;

/// <summary>
/// One-shot flags the client's UI polls instead of spamming the chat: the welcome window and the
/// Dracorruna element picker. Keyed by character/account and consumed on read.
/// </summary>
public static class UiFlags
{
    private static readonly ConcurrentDictionary<long, string> Welcome = new();

    public static void WelcomeFor(long characterId, string text)
        => Welcome[characterId] = text;

    public static string? TakeWelcome(long characterId)
        => Welcome.TryRemove(characterId, out var text) ? text : null;
}
