namespace SimRacing;

internal enum RaceFlag { None, Green, Blue, Yellow, FullCourseYellow, Red, Checkered }
internal enum PitPhase { None, Requested, Entering, Stopped, Exiting }

/// <summary>Temperature in °C, pressure in kPa, tread from 1 (new) to 0. Null: this game does not tell.</summary>
internal sealed record Tyre(double? Temp, double? Optimal, double? Pressure, double? Tread, double? Brake, string Compound, bool Broken)
{
    /// <summary>Temperature of the rubber across the tyre, from left to right as seen from behind; empty: not told.</summary>
    public double[] Surface { get; init; } = [];
}

/// <summary>The car in front or behind: seconds, or whole laps when it is a lap or more away.</summary>
internal sealed record Gap(double? Seconds, int Laps);

/// <summary>Something you can change in the car while driving. Max null: no fixed number of steps (brake bias).</summary>
internal sealed record CarValue(double Now, int? Max);

/// <summary>
/// What every key and dial draws from, whatever game it came from. A game that does not tell something leaves it null,
/// and then a dash is shown, never a guess.
/// </summary>
internal sealed record RaceState
{
    public string Car = "", Track = "", Class = "", Session = "";
    public bool Race;
    /// <summary>Game clock; standing still means paused.</summary>
    public double Clock;
    public double? Fuel, FuelTank, Energy;
    public Tyre[] Tyres = [];
    public int Place, Cars, ClassPlace, ClassCars;
    public Gap? Ahead, Behind, ClassAhead, ClassBehind;
    public RaceFlag Flag;
    public string FlagNote = "";
    public double? TimeLeft;
    /// <summary>Total laps of a race over laps; null for a race on time.</summary>
    public int? RaceLaps;
    /// <summary>Laps completed, and how far into this one (0 to 1).</summary>
    public int Laps;
    public double LapPart;
    public double? Last, Best, Delta;
    public bool LapValid = true;
    public bool InPits;
    public PitPhase Pit;
    public bool? Limiter, Lights;
    /// <summary>By id, see CarSetting.All.</summary>
    public Dictionary<string, CarValue> CarValues = new();
}

/// <summary>A game: how to see that it runs and how to read it. The rest of the plugin knows no games.</summary>
internal interface IGame
{
    string Name { get; }
    /// <summary>Exe name without .exe; keys are only sent while this one is in front.</summary>
    string Process { get; }
    /// <summary>What to do in the game when it runs but gives no data.</summary>
    string Hint { get; }
    /// <summary>True once the game shares data, also in its menus.</summary>
    bool Connected { get; }
    /// <summary>Null when you are not in a car.</summary>
    RaceState? Read();
    void Close();
    string Report();
}

internal sealed record CarSetting(string Id, string Name, string Down, string Up, string Unit = "")
{
    // Keep in step with SETTINGS in pi.html.
    public static readonly CarSetting[] All =
    [
        new("bias", "Brake bias", "biasDown", "biasUp", "%"),
        new("migration", "Brake migration", "migrationDown", "migrationUp"),
        new("tc", "TC", "tcDown", "tcUp"),
        new("tcCut", "TC cut", "tcCutDown", "tcCutUp"),
        new("tcSlip", "TC slip", "tcSlipDown", "tcSlipUp"),
        new("abs", "ABS", "absDown", "absUp"),
        new("map", "Motor map", "mapDown", "mapUp"),
        new("barFront", "Front bar", "barFrontDown", "barFrontUp"),
        new("barRear", "Rear bar", "barRearDown", "barRearUp"),
    ];

    public static CarSetting? Find(string? id) => All.FirstOrDefault(s => s.Id == id);
}

/// <summary>Use of fuel or energy per lap, over the last clean laps: no pit lane, no refill, no full course yellow, no half lap.</summary>
internal sealed class Usage
{
    private readonly Queue<double> _laps = new();
    private double? _start, _previous;
    private bool _clean;

    public double? PerLap { get; private set; }

    public void Update(double? now, bool newLap, bool dirty)
    {
        if (now is not { } v) { _start = _previous = null; return; }
        if (_previous is { } p && v > p + Math.Max(0.002, p * 0.002)) _clean = false; // refilled
        if (dirty) _clean = false;
        if (newLap)
        {
            if (_clean && _start is { } s && s - v > 0)
            {
                _laps.Enqueue(s - v);
                while (_laps.Count > 5) _laps.Dequeue();
                PerLap = _laps.Average();
            }
            _start = v;
            _clean = !dirty;
        }
        _previous = v;
    }

    public double? LapsLeft(double? now) => now is { } v && PerLap is { } l and > 0 ? v / l : null;

    /// <summary>Another session: the lap that was going on does not count, what was learned does.</summary>
    public void Break() { _start = _previous = null; _clean = false; }
}

/// <summary>What has to be worked out from one moment to the next: use per lap, laps to go and the values you started with.</summary>
internal sealed class Tracker
{
    private readonly Dictionary<string, (Usage Fuel, Usage Energy)> _byCar = new();
    private (Usage Fuel, Usage Energy) _use = (new(), new());
    private string _session = "", _car = "";
    private int _laps = -1;
    private double _clock;

    public readonly Dictionary<string, double> StartValues = new();
    public Usage Fuel => _use.Fuel;
    public Usage Energy => _use.Energy;

    public void Update(RaceState s)
    {
        string car = s.Car + "|" + s.Track;
        if (car != _car || s.Session != _session || s.Clock < _clock - 1 || s.Laps < _laps)
        {
            if (!_byCar.TryGetValue(car, out _use)) _use = _byCar[car] = (new(), new());
            _use.Fuel.Break(); _use.Energy.Break();
            (_car, _session, _laps) = (car, s.Session, s.Laps);
            StartValues.Clear();
        }
        _clock = s.Clock;
        foreach (var (id, v) in s.CarValues) StartValues.TryAdd(id, v.Now);
        bool newLap = s.Laps > _laps, dirty = s.InPits || s.Flag is RaceFlag.FullCourseYellow or RaceFlag.Red;
        _laps = s.Laps;
        _use.Fuel.Update(s.Fuel, newLap, dirty);
        _use.Energy.Update(s.Energy, newLap, dirty);
    }

    /// <summary>Laps you can still drive, and which of the two runs out first.</summary>
    public (double Laps, bool Energy)? LapsLeft(RaceState s)
    {
        double? f = Fuel.LapsLeft(s.Fuel), e = Energy.LapsLeft(s.Energy);
        if (f == null && e == null) return null;
        return e is { } x && (f == null || x <= f) ? (x, true) : (f!.Value, false);
    }

    /// <summary>Laps until the finish. In a race on time this is an estimate from your own lap time.</summary>
    public static double? LapsToGo(RaceState s)
    {
        if (!s.Race) return null;
        if (s.RaceLaps is { } total) return Math.Max(0, total - s.Laps - s.LapPart);
        if (s.TimeLeft is not { } left || (s.Last ?? s.Best) is not { } lap || lap <= 0) return null;
        return Math.Max(0, Math.Ceiling(Math.Max(0, left) / lap + s.LapPart) - s.LapPart);
    }
}
