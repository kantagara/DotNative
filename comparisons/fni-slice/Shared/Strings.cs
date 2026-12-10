namespace FniSlice.Shared;

/// <summary>All UI text, English and Serbian (Latin). Unknown keys return the key.</summary>
public static class Strings
{
    private static readonly Dictionary<string, (string En, string Sr)> Table = new()
    {
        ["app_name"] = ("FNI Slice", "FNI Slice"),
        ["tagline"] = ("Find players. Play more.", "Nađi igrače. Igraj više."),
        ["log_in"] = ("Log in", "Prijava"),
        ["language"] = ("Language: EN", "Jezik: SR"),
        ["email"] = ("Email", "Email"),
        ["password"] = ("Password", "Lozinka"),
        ["login_failed"] = ("Invalid email or password.", "Pogrešan email ili lozinka."),
        ["tab_games"] = ("Games", "Igre"),
        ["tab_chats"] = ("Chats", "Četovi"),
        ["tab_profile"] = ("Profile", "Profil"),
        ["all"] = ("All", "Sve"),
        ["players"] = ("{0}/{1} players", "{0}/{1} igrača"),
        ["free"] = ("Free", "Besplatno"),
        ["price"] = ("{0} RSD", "{0} RSD"),
        ["open_maps"] = ("Open in Maps", "Otvori u mapama"),
        ["share"] = ("Share", "Podeli"),
        ["join"] = ("Join", "Pridruži se"),
        ["joined"] = ("Joined", "Pridružen"),
        ["search_chats"] = ("Search chats", "Pretraži četove"),
        ["change_photo"] = ("Change photo", "Promeni sliku"),
        ["notifications"] = ("Notifications", "Obaveštenja"),
        ["log_out"] = ("Log out", "Odjava"),
        ["not_available"] = ("Not available", "Nije dostupno"),
        ["sport_football"] = ("Football", "Fudbal"),
        ["sport_basketball"] = ("Basketball", "Košarka"),
        ["sport_tennis"] = ("Tennis", "Tenis"),
        ["sport_padel"] = ("Padel", "Padel"),
        ["sport_volleyball"] = ("Volleyball", "Odbojka"),
        ["sport_handball"] = ("Handball", "Rukomet"),
        ["sport_badminton"] = ("Badminton", "Badminton"),
        ["sport_table_tennis"] = ("Table tennis", "Stoni tenis"),
        ["sport_running"] = ("Running", "Trčanje"),
        ["sport_cycling"] = ("Cycling", "Biciklizam"),
        ["sport_swimming"] = ("Swimming", "Plivanje"),
        ["sport_hiking"] = ("Hiking", "Planinarenje"),
        ["sport_e_games"] = ("E-Games", "E-igre"),
        ["sport_board_games"] = ("Board games", "Društvene igre"),
    };

    public static string Get(string key, string lang) =>
        Table.TryGetValue(key, out var value) ? (lang == "sr" ? value.Sr : value.En) : key;

    public static string Format(string key, string lang, params object[] args) =>
        string.Format(Get(key, lang), args);

    public static string SportName(string sportId, string lang) => Get("sport_" + sportId, lang);
}
