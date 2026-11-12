namespace F1;

/// <summary>The racing series a "follow series" key works for. F1 is the plugin as it always was.</summary>
public enum SeriesId { F1, F2, F3, MotoGP, Moto2, IndyCar }

public static class Series
{
    public static readonly SeriesId[] Order = { SeriesId.F1, SeriesId.F2, SeriesId.F3, SeriesId.MotoGP, SeriesId.Moto2, SeriesId.IndyCar };

    /// <summary>The series chosen with the Series key (stored in the settings; F1 when unknown).</summary>
    public static SeriesId Current =>
        Enum.TryParse<SeriesId>(Store.Current.Series, out var s) ? s : SeriesId.F1;

    public static SeriesId Next(SeriesId s) => Order[(Array.IndexOf(Order, s) + 1) % Order.Length];

    public static string Name(SeriesId s) => s switch
    {
        SeriesId.F1 => "F1", SeriesId.F2 => "F2", SeriesId.F3 => "F3",
        SeriesId.MotoGP => "MotoGP", SeriesId.Moto2 => "Moto2", SeriesId.IndyCar => "IndyCar",
        _ => s.ToString(),
    };

    /// <summary>Accent colour of the series (keys and dials).</summary>
    public static string Color(SeriesId s) => s switch
    {
        SeriesId.F2 => "#009CDE",
        SeriesId.F3 => "#E5007E",
        SeriesId.MotoGP => "#C80000",
        SeriesId.Moto2 => "#6C2BD9",
        SeriesId.IndyCar => "#1E5BC6",
        _ => Art.Red,
    };

    /// <summary>F2 and F3 are F1 TV content: watched in MultiViewer, with the same player controls as F1.</summary>
    public static bool UsesMultiViewer(SeriesId s) => s is SeriesId.F1 or SeriesId.F2 or SeriesId.F3;

    /// <summary>MotoGP, Moto2 and IndyCar play in Chrome and are controlled through the extension.</summary>
    public static bool UsesBrowser(SeriesId s) => !UsesMultiViewer(s);

    /// <summary>Page that the Race/Quali/Mode keys open for a browser series (can be changed in the settings).</summary>
    public static string WatchUrl(SeriesId s) => s switch
    {
        SeriesId.MotoGP or SeriesId.Moto2 => Store.Current.MotoGpUrl,
        SeriesId.IndyCar => Store.Current.IndyCarUrl,
        _ => "",
    };
}
