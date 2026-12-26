using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json.Nodes;

namespace SimRacing;

/// <summary>Drives a made-up race through the real reader, without the game: "StanSimRacing.exe --test folder" also writes every picture.</summary>
internal static unsafe class SelfTest
{
    private static int _bad;

    private static void Is(string what, object? got, object? want)
    {
        bool ok = got is double a && want is double b ? Math.Abs(a - b) < 0.01 : Equals(got, want);
        if (!ok) _bad++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}: {got ?? "null"}{(ok ? "" : $" (should be {want ?? "null"})")}");
    }

    private static void Put(byte* p, string s) { var b = Encoding.UTF8.GetBytes(s); for (int i = 0; i < b.Length; i++) p[i] = b[i]; p[b.Length] = 0; }

    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        Is("layout", LmuGame.CheckLayout(), null);
        string name = "SimRacing_SelfTest" + Environment.ProcessId; // several can run at once
        var none = new LmuGame("SimRacing_NotThere");
        Is("no game: nothing", none.Read(), null);

        using var map = MemoryMappedFile.CreateNew(name, LmuGame.Size);
        using var view = map.CreateViewAccessor();
        byte* p = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        var game = new LmuGame(name);
        Is("in the menu: nothing", game.Read(), null);
        Is("in the menu: connected", game.Connected, true);

        var info = (LmuScoringInfo*)(p + LmuGame.InfoAt);
        var cars = (LmuVehicle*)(p + LmuGame.CarsAt);
        // The player is third in the race data but fifth in the telemetry: the game keeps two orders.
        p[LmuGame.TelemetryAt] = 6; p[LmuGame.TelemetryAt + 1] = 4; p[LmuGame.TelemetryAt + 2] = 1;
        var t = (LmuTelemetry*)(p + LmuGame.TelemetryAt + 3) + 4;
        Put(info->TrackName, "Spa-Francorchamps");
        info->Session = 10; info->GamePhase = 5; info->InRealtime = 1; info->NumVehicles = 6; info->LapDist = 7000; info->EndET = 7200; info->MaxLaps = int.MaxValue;
        string[] classes = ["Hypercar", "Hypercar", "GT3", "GT3", "GT3", "GT3"];
        int[] ids = [11, 12, 77, 14, 15, 16], places = [1, 2, 4, 3, 5, 6];
        double[] behind = [0, 4.2, 81.5, 78.1, 83.9, 90];
        for (int i = 0; i < 6; i++)
        {
            cars[i].Id = ids[i]; cars[i].Place = (byte)places[i]; cars[i].TimeBehindLeader = behind[i]; cars[i].LapsBehindLeader = i == 5 ? 2 : i > 1 ? 1 : 0;
            Put(cars[i].VehicleClass, classes[i]);
        }
        var me = cars + 2;
        me->IsPlayer = 1; me->LastLap = 138.456; me->BestLap = 137.912; me->TotalLaps = 0;
        t->Id = 77; t->FuelCapacity = 100; t->Fuel = 90; t->VirtualEnergy = 0.9f; t->RearBrakeBias = 0.458; t->DeltaBest = -0.24;
        Put(t->VehicleModel, "Test GT3");
        t->Tc = 4; t->TcMax = 11; t->TcCut = 3; t->TcCutMax = 11; t->Abs = 5; t->AbsMax = 11; t->FrontBar = 3; t->FrontBarMax = 6; t->RearBar = 2; t->RearBarMax = 6; t->MotorMap = 1; t->MotorMapMax = 3;
        LmuWheel*[] wheels = [&t->FrontLeft, &t->FrontRight, &t->RearLeft, &t->RearRight];
        double[] temps = [92, 104, 88, 66];
        for (int i = 0; i < 4; i++) { wheels[i]->CarcassTemperature = temps[i] + 273.15; wheels[i]->OptimalTemp = 90; for (int k = 0; k < 3; k++) wheels[i]->Temperature[k] = temps[i] + 273.15 + (k - 1) * (i % 2 == 0 ? 9 : -9); wheels[i]->Pressure = 180 + i; wheels[i]->Wear = .93 - i * .16; wheels[i]->BrakeTemp = 300 + i * 200; wheels[i]->CompoundType = 1; }

        var track = new Tracker();
        RaceState s = null!;
        void Drive(double fuel, double energy, double seconds, Action? also = null)
        {
            t->Fuel = fuel; t->VirtualEnergy = (float)energy; t->ElapsedTime = info->CurrentET = seconds;
            also?.Invoke();
            s = game.Read()!;
            track.Update(s);
        }
        void Lap(double from, double used, double eFrom, double eUsed, int lap, Action? half = null)
        {
            Drive(from - used / 2, eFrom - eUsed / 2, lap * 138 + 69, () => { me->LapDist = 3500; half?.Invoke(); });
            Drive(from - used, eFrom - eUsed, lap * 138 + 138, () => { me->LapDist = 10; me->TotalLaps = (short)(lap + 1); });
        }

        Drive(90, .9, 5);
        Is("class place", s.ClassPlace, 2); Is("class cars", s.ClassCars, 4); Is("overall place", s.Place, 4);
        Is("gap to class ahead", s.ClassAhead!.Seconds, 3.4); Is("gap to class behind", s.ClassBehind!.Seconds, 2.4);
        Is("front brake bias", s.CarValues["bias"].Now, 54.2); Is("TC", s.CarValues["tc"], new CarValue(4, 11));
        Is("a setting this car lacks", s.CarValues.ContainsKey("migration"), false);
        Is("tyre temperature", s.Tyres[1].Temp, 104.0); Is("laps in a race on time", s.RaceLaps, null);
        Is("no use per lap yet", track.LapsLeft(s), null);
        Lap(90, 3, .9, .04, 0);
        Is("the first, half lap does not count", track.LapsLeft(s), null);
        Lap(87, 3, .86, .04, 1); Lap(84, 3.2, .82, .04, 2);
        Is("fuel per lap", track.Fuel.PerLap, 3.1); Is("energy per lap", track.Energy.PerLap, 0.04);
        Is("energy runs out first", track.LapsLeft(s)!.Value.Energy, true); Is("laps left", track.LapsLeft(s)!.Value.Laps, 19.5);
        Lap(80.8, 6, .78, .04, 3, () => info->GamePhase = 6);
        Is("flag", s.Flag, RaceFlag.FullCourseYellow); Is("a lap behind the safety car does not count", track.Fuel.PerLap, 3.1);
        info->GamePhase = 5;
        Lap(74.8, 3.1, .74, .04, 4);
        Is("nor the lap that began behind it", track.Fuel.PerLap, 3.1);
        Drive(100, 1, 5 * 138 + 30);
        Lap(100, 2, 1, .04, 5);
        Is("a lap with a refill does not count", track.Fuel.PerLap, 3.1);
        Is("laps to go", Tracker.LapsToGo(s), Math.Ceiling((7200 - 6 * 138) / 138.456 + 10 / 7000.0) - 10 / 7000.0);
        info->MaxLaps = 30; Drive(98, .96, 6 * 138 + 1);
        Is("laps to go in a race on laps", Tracker.LapsToGo(s), 24 - 10 / 7000.0);
        info->MaxLaps = int.MaxValue;
        Is("start value stays", track.StartValues["bias"], 54.2);
        info->Session = 11; Drive(98, .96, 0);
        Is("a new race keeps what it learned", track.Fuel.PerLap, 3.1);
        Is("sector yellow", Flagged(() => info->SectorFlag[1] = 1, () => info->SectorFlag[1] = 0).Flag, RaceFlag.Yellow);
        Is("blue", Flagged(() => me->Flag = 6, () => me->Flag = 0).Flag, RaceFlag.Blue);
        Is("no virtual energy", Flagged(() => t->VirtualEnergy = 0, () => t->VirtualEnergy = .96f).Energy, null);
        Is("nonsense is left out", Flagged(() => t->Fuel = double.NaN, () => t->Fuel = 98).Fuel, null);
        RaceState Flagged(Action on, Action off) { on(); var x = game.Read()!; off(); return x; }
        foreach (var (a, k) in Keys.Defaults) if (!Keys.Names.Contains(k)) Is("key of " + a, k, "a known key");
        Is("every default key once", Keys.Defaults.Values.Distinct().Count(), Keys.Defaults.Count);
        Is("every setting has keys", CarSetting.All.All(x => Keys.Defaults.ContainsKey(x.Up) && Keys.Defaults.ContainsKey(x.Down)), true);
        Is("nothing pressed outside the game", Keys.Send("F13", "Le Mans Ultimate"), false);

        // Pictures.
        void Save(string file, string url) => File.WriteAllBytes(Path.Combine(folder, file + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        s = game.Read()!;
        Save("k1-fuel", Art.LapsLeft(s, track, 3, 1.5));
        Save("k1-fuel-warm", Art.LapsLeft(s with { Energy = .1 }, track, 3, 1.5));
        Save("k1-fuel-hot", Art.LapsLeft(s with { Fuel = 3 }, track, 3, 1.5));
        Save("k1-fuel-first-lap", Art.LapsLeft(s, new Tracker(), 3, 1.5));
        Save("k1-fuel-details", Art.Rows("LAPS", Art.Dim, ("Fuel", "98.0 L"), ("Per lap", "3.10"), ("Energy", "96.0%"), ("Per lap", "4.0"), ("To go", "52.0")));
        foreach (var x in new[] { "temp", "tread", "pressure", "brakes" }) Save("k2-tyres-" + x, Art.Tyres(s, x, "psi"));
        foreach (var x in new[] { "temp", "tread", "pressure", "brakes" }) for (int i = 0; i < 4; i++) Save($"t-{x}-{i}", Art.Tyre(s.Tyres[i], i, x, "psi"));
        Save("t-worn-0", Art.Tyre(s.Tyres[0] with { Broken = true }, 0, "temp", "psi")); Save("t-worn-1", Art.Tyre(s.Tyres[1] with { Surface = [], Optimal = null }, 1, "temp", "psi"));
        Save("k4-flag-None", Art.Flag(s with { Flag = RaceFlag.None, FlagNote = "FORMATION" })); Save("k4-flag-open", Art.Flag(s with { Flag = RaceFlag.FullCourseYellow, FlagNote = "PITS OPEN" }));
        Save("k3-position", Art.Position(s, true)); Save("k3-position-overall", Art.Position(s with { Behind = new Gap(null, 2) }, false));
        foreach (var (f, note) in new[] { (RaceFlag.Green, ""), (RaceFlag.Yellow, "YELLOW"), (RaceFlag.FullCourseYellow, "PITS CLOSED"), (RaceFlag.Blue, "BLUE"), (RaceFlag.Red, "RED"), (RaceFlag.Checkered, "FINISH") })
            Save("k4-flag-" + f, Art.Flag(s with { Flag = f, FlagNote = note, TimeLeft = f == RaceFlag.Checkered ? 0 : 4329 }));
        Save("k5-limiter", Art.Button("limiter", false, Art.Cold)); Save("k5-limiter-on", Art.Button("limiter", true, Art.Cold, "LIMITER"));
        Save("k6-pit", Art.Button("pit", false, Art.Warm)); Save("k6-pit-on", Art.Button("pit", true, Art.Warm, "PIT"));
        Save("k7-laps", Art.Laps(s)); Save("k7-laps-invalid", Art.Laps(s with { LapValid = false, Delta = 1.31 }));
        Save("k8-lights", Art.Button("lights", true, Art.Cold)); Save("k8-wipers", Art.Button("wipers", false, Art.Cold));
        Save("k9-idle", Art.Idle("fuel")); Save("k9-idle-hint", Art.Idle("tyres", "ENABLE PLUGINS"));
        var bias = CarSetting.Find("bias")!; var tc = CarSetting.Find("tc")!;
        Save("d1-bias", Art.Setting(bias, new(54.2, null), 54.2, 0, 2, null, false)); Save("d1-bias-changed", Art.Setting(bias, new(56.5, null), 54.2, 0, 2, null, true));
        Save("d2-tc", Art.Setting(tc, new(4, 11), 4, 0, 5, null, false)); Save("d2-tc-warning", Art.Setting(tc, new(4, 11), 6, 0, 5, "Key not linked in the game", false));
        Save("d3-idle", Art.DialIdle("Front bar", "No game"));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) game.Read();
        Console.WriteLine($"reading: {clock.Elapsed.TotalMilliseconds / 100:0.00} ms");
        clock.Restart();
        for (int i = 0; i < 50; i++) { Art.Position(s, true); Art.Setting(tc, new(4, 11), 4, 0, 5, null, false); }
        Console.WriteLine($"a key and a dial: {clock.Elapsed.TotalMilliseconds / 50:0.0} ms");
        File.WriteAllText(Path.Combine(folder, "report.txt"), game.Report());

        // Key codes: what Windows makes of them.
        Is("F13", Keys.VirtualKey("F13"), 0x7Cu); Is("F16", Keys.VirtualKey("F16"), 0x7Fu); Is("F23", Keys.VirtualKey("F23"), 0x86u); Is("F24", Keys.VirtualKey("F24"), 0x87u);
        Is("F1", Keys.VirtualKey("F1"), 0x70u); Is("F12", Keys.VirtualKey("F12"), 0x7Bu); Is("Num -", Keys.VirtualKey("NumMinus"), 0x6Du); Is("Num +", Keys.VirtualKey("NumPlus"), 0x6Bu);
        Is("Windows takes our keys", Keys.Check(), true);

        t->Tc = 4; t->FrontBar = 3; info->Session = 10;
        PluginTest.Run(name, Is, new(() => t->Tc, v => t->Tc = (byte)v, () => t->LimiterActive, v => t->LimiterActive = (byte)v));

        view.SafeMemoryMappedViewHandle.ReleasePointer();
        Console.WriteLine(_bad == 0 ? "all good" : $"{_bad} failed");
        return _bad == 0 ? 0 : 1;
    }
}

/// <summary>The whole plugin against a pretended Stream Deck and a pretended game that listens to TC but not to the front bar.</summary>
internal static class PluginTest
{
    public sealed record Car(Func<int> Tc, Action<int> SetTc, Func<int> Limiter, Action<int> SetLimiter);

    public static void Run(string map, Action<string, object?, object?> Is, Car car)
    {
        var pressed = new List<string>();
        Keys.Pretend = k =>
        {
            lock (pressed) pressed.Add(k);
            // One at a time, as a game does: two presses never count as one.
            _ = Task.Delay(150).ContinueWith(_ => { lock (car) { if (k == "Num5") car.SetTc(car.Tc() + 1); if (k == "Num4") car.SetTc(car.Tc() - 1); if (k == "F13") car.SetLimiter(1 - car.Limiter()); } });
        };
        Task.Run(async () =>
        {
            int port;
            using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { probe.Start(); port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; }
            using var http = new System.Net.HttpListener();
            http.Prefixes.Add($"http://127.0.0.1:{port}/");
            http.Start();
            var plugin = new Plugin(port, "plugin", "registerPlugin", new LmuGame(map, System.Diagnostics.Process.GetCurrentProcess().ProcessName)).RunAsync();
            var deck = (await (await http.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
            var got = new List<JsonObject>();
            _ = Task.Run(async () =>
            {
                var buffer = new byte[1 << 20];
                try
                {
                    while (true)
                    {
                        int n = 0; System.Net.WebSockets.WebSocketReceiveResult r;
                        do { r = await deck.ReceiveAsync(new ArraySegment<byte>(buffer, n, buffer.Length - n), default); n += r.Count; } while (!r.EndOfMessage);
                        var m = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, n))!.AsObject();
                        lock (got) got.Add(m);
                    }
                }
                catch { }
            });
            Task Say(string ev, string context, JsonObject payload) => deck.SendAsync(Encoding.UTF8.GetBytes(new JsonObject { ["event"] = ev, ["context"] = context, ["action"] = "com.stan.simracing." + context, ["payload"] = payload }.ToJsonString()), System.Net.WebSockets.WebSocketMessageType.Text, true, default);
            int Pictures(string context) { lock (got) return got.Count(m => (string?)m["context"] == context && (string?)m["event"] is "setImage" or "setFeedback"); }
            JsonObject? Panel() { lock (got) return got.LastOrDefault(m => (string?)m["event"] == "sendToPropertyInspector")?["payload"] as JsonObject; }
            async Task Click(string context) { await Say("dialDown", context, new()); await Task.Delay(40); await Say("dialUp", context, new()); await Task.Delay(40); }

            string[] all = ["fuel", "tyres", "position", "flag", "laps", "limiter", "pit", "button", "brake", "aids", "bars"];
            foreach (var c in all) await Say("willAppear", c, new() { ["settings"] = new JsonObject() });
            await Task.Delay(2500);
            foreach (var c in all) Is("draws " + c, Pictures(c) > 0, true);
            await Say("dialRotate", "aids", new() { ["ticks"] = 2 });
            await Task.Delay(600);
            Is("two ticks up", car.Tc(), 6);
            await Click("aids"); await Click("aids"); // double: back to start
            await Task.Delay(1500);
            Is("double-click goes back to the start value", car.Tc(), 4);
            pressed.Clear();
            await Click("aids");
            await Task.Delay(600);
            lock (got) Is("click goes to the next setting", (string?)got.Last(m => (string?)m["event"] == "setSettings")["payload"]!["item"], "tcCut");
            await Say("dialRotate", "aids", new() { ["ticks"] = -1 });
            await Say("dialRotate", "bars", new() { ["ticks"] = 1 });
            await Task.Delay(2000);
            Is("keys pressed", string.Join(",", pressed), "Num7,F19");
            await Say("propertyInspectorDidAppear", "bars", new());
            await Task.Delay(200);
            Is("the panel knows the game", (bool?)Panel()?["connected"], true);
            Is("a key the game does not know is noticed", string.Join(",", Panel()!["failed"]!.AsArray().Select(x => (string?)x)), "tcCut,barFront");
            foreach (var c in new[] { "tyres", "fuel" }) await Say("didReceiveSettings", c, new() { ["settings"] = new JsonObject { ["tyre"] = "FL" } });
            await Say("keyDown", "tyres", new());
            await Task.Delay(300);
            lock (got) Is("a tyre key goes to tread", (string?)got.Last(m => (string?)m["event"] == "setSettings")["payload"]!["show"], "tread");
            await Say("keyDown", "limiter", new());
            await Task.Delay(500);
            Is("limiter on", car.Limiter(), 1);
            await Say("didReceiveGlobalSettings", "plugin", new() { ["settings"] = new JsonObject { ["keys"] = new JsonObject { ["limiter"] = "K" } } });
            await Say("keyDown", "limiter", new());
            await Task.Delay(200);
            Is("another key chosen", pressed[^1], "K");
            deck.Abort();
            await Task.WhenAny(plugin, Task.Delay(1000));
        }).GetAwaiter().GetResult();
        Keys.Pretend = null;
    }
}
