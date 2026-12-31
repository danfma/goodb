namespace Goodb.Abstractions.Mapping;

/// <summary>
/// What the name of a time zone of IANA looks like (093). PostgreSQL reads a text that is no zone it knows as a zone of
/// POSIX, which always has an offset, and reads the sign of it the other way round; some texts it reads as abbreviations.
/// So a text of another shape is refused, without asking a database about it.
/// </summary>
internal static class TimeZoneShape
{
    /// <summary>
    /// A regular expression that .NET and PostgreSQL read alike, matched against the whole text: an area and names
    /// without digits, the zones <c>Etc/GMT</c> of an offset, or one of the names that have no <c>/</c>. The files
    /// under <c>posix/</c> and <c>right/</c>, in any case, are refused: a server with the rules of its system takes
    /// them, and those of <c>right/</c> count leap seconds. It has no backslash and no quote, so that it can be written
    /// in the text of SQL.
    /// </summary>
    public const string Pattern =
        "^(?![Pp][Oo][Ss][Ii][Xx]/|[Rr][Ii][Gg][Hh][Tt]/)"
        + "([A-Za-z_-]+(/[A-Za-z_-]+)+"
        + "|Etc/GMT(0|[+]([0-9]|1[0-2])|-([0-9]|1[0-4]))"
        + "|Cuba|Egypt|Eire|GB|GB-Eire|GMT|GMT[+]0|GMT-0|GMT0|Greenwich|Hongkong|Iceland|Iran|Israel|Jamaica|Japan"
        + "|Kwajalein|Libya|NZ|NZ-CHAT|Navajo|PRC|Poland|Portugal|ROC|ROK|Singapore|Turkey|UCT|UTC|Universal|W-SU"
        + "|Zulu)$";
}
