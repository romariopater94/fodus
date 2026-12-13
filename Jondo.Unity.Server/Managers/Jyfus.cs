namespace Jondo.Unity.Server.Managers;

/// <summary>
/// The Jyfus: a hand-forged Dofus granting +50 to each element and +100 vitality from its
/// template's effects, plus 200 % more experience for whoever wears it. The client shows the
/// name «Jyfus» through JondoFix; the server only needs the template id.
/// </summary>
public static class Jyfus
{
    public const int TemplateId = 30356;

    /// <summary>Whether the character in session has the Dofus equipped.</summary>
    public static bool Worn() => Equipment.WornTemplates().Contains(TemplateId);

    /// <summary>An experience gain with the Dofus's +200 % on top, left alone otherwise.</summary>
    public static long With(long experience)
        => experience > 0 && Worn() ? experience + experience * 2 : experience;
}
