namespace Jondo.Unity.Server.Managers;

/// <summary>
/// The breed code sent to the client. JondoFix registers breed 21 in the 3.6 client's breed
/// data, so the database breed now goes out unchanged: no 21 -> Forgelance translation.
/// </summary>
public static class ClientBreed
{
    public static int Of(int breed) => breed;
}
