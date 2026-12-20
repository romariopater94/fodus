namespace Jondo.Unity.Server.Managers;

/// <summary>
/// The breed code a 3.6 client can resolve. Its data roots stop at breed 20, so a character
/// stored as Belíade (21) is announced as a Forgelance on the wire. The database keeps the
/// real breed for looks, spells and stat costs; only the outgoing protocol is translated.
/// </summary>
public static class ClientBreed
{
    public const int Beliade = 21;
    public const int Forgelance = 20;

    public static int Of(int breed) => breed == Beliade ? Forgelance : breed;
}
