using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace SimRacing;

// The memory block "LMU_Data" that Le Mans Ultimate (1.2 and later) shares by itself once Settings > Gameplay > Enable
// Plugins is on. Field order and sizes as in the header in the game's Support folder; LmuGame.CheckLayout guards the sizes.

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct Vec3 { public double X, Y, Z; }

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal unsafe struct LmuWheel
{
    public double SuspensionDeflection, RideHeight, SuspForce, BrakeTemp, BrakePressure, Rotation, LateralPatchVel, LongitudinalPatchVel,
        LateralGroundVel, LongitudinalGroundVel, Camber, LateralForce, LongitudinalForce, TireLoad, GripFract, Pressure;
    public fixed double Temperature[3];
    public double Wear;
    public fixed byte TerrainName[16];
    public byte SurfaceType, Flat, Detached, StaticUndeflectedRadius;
    public double VerticalTireDeflection, WheelYLocation, Toe, CarcassTemperature;
    public fixed double InnerLayerTemperature[3];
    public float OptimalTemp;
    public byte CompoundIndex, CompoundType;
    public fixed byte Expansion[18];
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal unsafe struct LmuTelemetry
{
    public int Id;
    public double DeltaTime, ElapsedTime;
    public int LapNumber;
    public double LapStartET;
    public fixed byte VehicleName[64];
    public fixed byte TrackName[64];
    public Vec3 Pos, LocalVel, LocalAccel, Ori0, Ori1, Ori2, LocalRot, LocalRotAccel;
    public int Gear;
    public double EngineRpm, WaterTemp, OilTemp, ClutchRpm, UnfilteredThrottle, UnfilteredBrake, UnfilteredSteering, UnfilteredClutch,
        FilteredThrottle, FilteredBrake, FilteredSteering, FilteredClutch, SteeringShaftTorque, Front3rdDeflection, Rear3rdDeflection,
        FrontWingHeight, FrontRideHeight, RearRideHeight, Drag, FrontDownforce, RearDownforce, Fuel, EngineMaxRpm;
    public byte ScheduledStops, Overheating, Detached, Headlights;
    public fixed byte DentSeverity[8];
    public double LastImpactET, LastImpactMagnitude;
    public Vec3 LastImpactPos;
    public double EngineTorque;
    public int CurrentSector;
    public byte SpeedLimiter, MaxGears, FrontCompoundIndex, RearCompoundIndex;
    public double FuelCapacity;
    public byte FrontFlap, RearFlap, RearFlapLegal, IgnitionStarter;
    public fixed byte FrontCompoundName[18];
    public fixed byte RearCompoundName[18];
    public byte SpeedLimiterAvailable, AntiStall;
    public fixed byte Unused[2];
    public float VisualSteeringRange;
    public double RearBrakeBias, TurboBoost;
    public fixed float PhysicsToGraphics[3];
    public float PhysicalSteeringRange;
    public double DeltaBest, BatteryCharge, BoostTorque, BoostRpm, BoostTemp, BoostWaterTemp;
    public byte BoostState, LapInvalidated, AbsActive, TcActive, LimiterActive, WiperState;
    public byte Tc, TcMax, TcSlip, TcSlipMax, TcCut, TcCutMax, Abs, AbsMax, MotorMap, MotorMapMax, Migration, MigrationMax,
        FrontBar, FrontBarMax, RearBar, RearBarMax, LiftAndCoast, TrackLimitsSteps;
    public float Regen, StateOfCharge, VirtualEnergy, GapCarAhead, GapCarBehind, GapPlaceAhead, GapPlaceBehind;
    public fixed byte VehicleModel[30];
    public byte VehicleClass, VehicleChampionship;
    public fixed byte Expansion[20];
    public LmuWheel FrontLeft, FrontRight, RearLeft, RearRight;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal unsafe struct LmuScoringInfo
{
    public fixed byte TrackName[64];
    public int Session;
    public double CurrentET, EndET;
    public int MaxLaps;
    public double LapDist;
    public fixed byte ResultsPointer[8];
    public int NumVehicles;
    public byte GamePhase;
    public sbyte YellowState;
    public fixed byte SectorFlag[3];
    public byte StartLight, NumRedLights, InRealtime;
    public fixed byte PlayerName[32];
    public fixed byte PlrFileName[64];
    public double DarkCloud, Raining, AmbientTemp, TrackTemp;
    public Vec3 Wind;
    public double MinWetness, MaxWetness;
    public byte GameMode, PasswordProtected;
    public ushort ServerPort;
    public uint ServerIp;
    public int MaxPlayers;
    public fixed byte ServerName[32];
    public float StartET;
    public double AvgWetness;
    public float TimeRemaining, TimeOfDay;
    public byte FixedSetup, GripLevel, CloudCoverage, LimitsStepsPerPenalty, LimitsStepsPerPoint;
    public fixed byte Expansion[187];
    public fixed byte VehiclePointer[8];
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal unsafe struct LmuVehicle
{
    public int Id;
    public fixed byte DriverName[32];
    public fixed byte VehicleName[64];
    public short TotalLaps;
    public sbyte Sector, FinishStatus;
    public double LapDist, PathLateral, TrackEdge, BestSector1, BestSector2, BestLap, LastSector1, LastSector2, LastLap, CurSector1, CurSector2;
    public short NumPitstops, NumPenalties;
    public byte IsPlayer;
    public sbyte Control;
    public byte InPits, Place;
    public fixed byte VehicleClass[32];
    public double TimeBehindNext;
    public int LapsBehindNext;
    public double TimeBehindLeader;
    public int LapsBehindLeader;
    public double LapStartET;
    public Vec3 Pos, LocalVel, LocalAccel, Ori0, Ori1, Ori2, LocalRot, LocalRotAccel;
    public byte Headlights, PitState, ServerScored, IndividualPhase;
    public int Qualification;
    public double TimeIntoLap, EstimatedLap;
    public fixed byte PitGroup[24];
    public byte Flag, UnderYellow, CountLapFlag, InGarage;
    public fixed byte UpgradePack[16];
    public float PitLapDist, BestLapSector1, BestLapSector2;
    public ulong SteamId;
    public fixed byte VehFilename[32];
    public short AttackMode;
    public byte FuelFraction, DrsState;
    public fixed byte Expansion[4];
}

/// <summary>Le Mans Ultimate. Only reads: the block is opened read-only and never made by us.</summary>
internal sealed unsafe class LmuGame : IGame
{
    public const int MaxCars = 104;
    // general (332) + paths (5 x 260) | scoring info + stream size (12) + cars + stream (65536) | 3 counters + telemetry per car
    public const int InfoAt = 332 + 1300, CarsAt = InfoAt + 548 + 12, TelemetryAt = CarsAt + MaxCars * 584 + 65536, Size = TelemetryAt + 4 + MaxCars * 1888;
    private const int FirstTelemetry = TelemetryAt + 3;

    private readonly string _map;
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;
    private readonly byte[] _data = new byte[Size];

    public LmuGame(string map = "LMU_Data", string process = "Le Mans Ultimate") => (_map, Process) = (map, process);

    public string Name => "Le Mans Ultimate";
    public string Process { get; }
    public string Hint => "Settings > Gameplay > Enable Plugins: On, then restart the game";
    public bool Connected => _view != null;

    public static string? CheckLayout()
    {
        var bad = new List<string>();
        void Check(string what, int is_, int want) { if (is_ != want) bad.Add($"{what} is {is_}, should be {want}"); }
        Check("wheel", sizeof(LmuWheel), 260);
        Check("telemetry", sizeof(LmuTelemetry), 1888);
        Check("scoring info", sizeof(LmuScoringInfo), 548);
        Check("car", sizeof(LmuVehicle), 584);
        Check("telemetry block", TelemetryAt, 128464);
        return bad.Count == 0 ? null : string.Join("; ", bad);
    }

    public void Close()
    {
        _view?.Dispose(); _file?.Dispose();
        _view = null; _file = null;
    }

    private bool Copy()
    {
        if (_view == null)
        {
            try
            {
                _file = MemoryMappedFile.OpenExisting(_map, MemoryMappedFileRights.Read);
                _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                if (_view.Capacity < Size) { Log.Write($"LMU_Data is {_view.Capacity} bytes, expected {Size}"); Close(); return false; }
                Log.Write("LMU_Data opened");
            }
            catch (FileNotFoundException) { return false; }
            catch (Exception e) { Log.Write("LMU_Data: " + e.Message); Close(); return false; }
        }
        // The game may be writing while we copy: take it again when a clock moved in the meantime.
        for (int i = 0; i < 4; i++)
        {
            var before = Clocks();
            _view!.ReadArray(0, _data, 0, Size);
            if (before == Clocks()) break;
        }
        return true;

        (double, double, byte) Clocks()
        {
            byte at = _view!.ReadByte(TelemetryAt + 1);
            return (_view.ReadDouble(InfoAt + 68), at < MaxCars ? _view.ReadDouble(FirstTelemetry + at * 1888 + 12) : 0, at);
        }
    }

    private static string Text(byte* p, int max)
    {
        int n = 0;
        while (n < max && p[n] != 0) n++;
        return Encoding.UTF8.GetString(p, n);
    }

    private static double? Some(double v, double low, double high) => double.IsFinite(v) && v >= low && v <= high ? v : null;

    public RaceState? Read()
    {
        if (!Copy()) return null;
        fixed (byte* p = _data)
        {
            int at = p[TelemetryAt + 1];
            if (p[TelemetryAt + 2] == 0 || at >= MaxCars) return null;
            var t = (LmuTelemetry*)(p + FirstTelemetry + at * sizeof(LmuTelemetry));
            var info = (LmuScoringInfo*)(p + InfoAt);
            var cars = (LmuVehicle*)(p + CarsAt);
            int n = Math.Clamp(info->NumVehicles, 0, MaxCars);
            LmuVehicle* me = null;
            for (int i = 0; i < n; i++) if (cars[i].Id == t->Id && cars[i].IsPlayer != 0) me = cars + i;
            if (me == null) for (int i = 0; i < n; i++) if (cars[i].IsPlayer != 0) me = cars + i;
            if (me == null || info->InRealtime == 0) return null;

            string cls = Text(me->VehicleClass, 32);
            bool race = info->Session >= 10;
            int classPlace = 1, classCars = 0;
            LmuVehicle* ahead = null, behind = null, classAhead = null, classBehind = null;
            for (int i = 0; i < n; i++)
            {
                var c = cars + i;
                if (c->Place == 0) continue;
                bool same = Text(c->VehicleClass, 32) == cls;
                if (same) classCars++;
                if (c == me) continue;
                if (c->Place < me->Place)
                {
                    if (same) classPlace++;
                    if (ahead == null || c->Place > ahead->Place) ahead = c;
                    if (same && (classAhead == null || c->Place > classAhead->Place)) classAhead = c;
                }
                else if (c->Place > me->Place)
                {
                    if (behind == null || c->Place < behind->Place) behind = c;
                    if (same && (classBehind == null || c->Place < classBehind->Place)) classBehind = c;
                }
            }

            var s = new RaceState
            {
                Car = Text(t->VehicleModel, 30) is { Length: > 0 } model ? model : Text(t->VehicleName, 64),
                Track = Text(info->TrackName, 64), Class = cls, Session = info->Session.ToString(), Race = race, Clock = t->ElapsedTime,
                Fuel = Some(t->Fuel, 0, 500), FuelTank = Some(t->FuelCapacity, 1, 500),
                // Reads 0 on cars without virtual energy.
                Energy = Some(t->VirtualEnergy, 0.0001, 1.01),
                Tyres = [Wheel(&t->FrontLeft), Wheel(&t->FrontRight), Wheel(&t->RearLeft), Wheel(&t->RearRight)],
                Place = me->Place, Cars = n, ClassPlace = classPlace, ClassCars = classCars,
                Ahead = Between(ahead, me, race), Behind = Between(me, behind, race),
                ClassAhead = Between(classAhead, me, race), ClassBehind = Between(me, classBehind, race),
                TimeLeft = info->EndET > 0 ? Some(info->EndET - info->CurrentET, -86400, 172800) is { } left ? Math.Max(0, left) : null : null,
                RaceLaps = race && info->MaxLaps is > 0 and < 10000 ? info->MaxLaps : null,
                Laps = me->TotalLaps, LapPart = info->LapDist > 0 ? Math.Clamp(me->LapDist / info->LapDist, 0, 1) : 0,
                Last = Some(me->LastLap, 1, 3600), Best = Some(me->BestLap, 1, 3600), Delta = me->BestLap > 0 ? Some(t->DeltaBest, -999, 999) : null,
                LapValid = t->LapInvalidated == 0,
                InPits = me->InPits != 0 || me->InGarage != 0, Pit = me->PitState <= 4 ? (PitPhase)me->PitState : PitPhase.None,
                Limiter = t->LimiterActive != 0, Lights = t->Headlights != 0,
            };
            (s.Flag, s.FlagNote) = FlagOf(info, me);

            if (Some(t->RearBrakeBias, 0.01, 0.99) is { } rear) s.CarValues["bias"] = new((1 - rear) * 100, null);
            void Level(string id, byte now, byte max) { if (max > 0) s.CarValues[id] = new(now, max); }
            Level("migration", t->Migration, t->MigrationMax);
            Level("tc", t->Tc, t->TcMax);
            Level("tcCut", t->TcCut, t->TcCutMax);
            Level("tcSlip", t->TcSlip, t->TcSlipMax);
            Level("abs", t->Abs, t->AbsMax);
            Level("map", t->MotorMap, t->MotorMapMax);
            Level("barFront", t->FrontBar, t->FrontBarMax);
            Level("barRear", t->RearBar, t->RearBarMax);
            return s;
        }
    }

    private static Tyre Wheel(LmuWheel* w) => new(
        Some(w->CarcassTemperature - 273.15, -60, 400), Some(w->OptimalTemp, 20, 200), Some(w->Pressure, 1, 600), Some(w->Wear, 0, 1),
        Some(w->BrakeTemp, -60, 2000), w->CompoundType switch { 0 => "S", 1 => "M", 2 => "H", 3 => "W", _ => "" }, w->Flat != 0 || w->Detached != 0)
    { Surface = Enumerable.Range(0, 3).Select(i => w->Temperature[i] - 273.15).ToArray() is var t && t.All(v => v is > -60 and < 500) ? t : [] };

    /// <summary>In a race the time on track; before it the difference between the best laps.</summary>
    private static Gap? Between(LmuVehicle* front, LmuVehicle* back, bool race)
    {
        if (front == null || back == null) return null;
        if (!race) return front->BestLap > 0 && back->BestLap > 0 ? new Gap(Math.Abs(back->BestLap - front->BestLap), 0) : new Gap(null, 0);
        int laps = back->LapsBehindLeader - front->LapsBehindLeader;
        if (laps > 0) return new Gap(null, laps);
        double d = back->TimeBehindLeader - front->TimeBehindLeader;
        return new Gap(double.IsFinite(d) && d >= 0 ? d : null, 0);
    }

    private static (RaceFlag, string) FlagOf(LmuScoringInfo* i, LmuVehicle* me)
    {
        if (i->GamePhase == 8 || me->FinishStatus == 1) return (RaceFlag.Checkered, "FINISH");
        if (i->GamePhase == 7) return (RaceFlag.Red, "RED");
        if (i->GamePhase == 6) return (RaceFlag.FullCourseYellow, i->YellowState switch { 2 or 3 => "PITS CLOSED", 4 => "PITS OPEN", 5 => "LAST LAP", 6 => "RESTART", _ => "FCY" });
        if (me->Flag == 6) return (RaceFlag.Blue, "BLUE");
        for (int k = 0; k < 3; k++) if (i->SectorFlag[k] == 1) return (RaceFlag.Yellow, "YELLOW");
        return i->GamePhase == 5 ? (RaceFlag.Green, "") : (RaceFlag.None, i->GamePhase switch { 3 => "FORMATION", 4 => "START", 9 => "PAUSED", _ => "" });
    }

    /// <summary>For checking on a real rig: the raw values behind every key and dial. No names of drivers or servers.</summary>
    public string Report()
    {
        var r = new StringBuilder();
        r.AppendLine($"layout: {CheckLayout() ?? "ok"}; block opened: {Connected}{(_view != null ? $" ({_view.Capacity} bytes, {Size} expected)" : "")}");
        if (!Copy()) return r.AppendLine("no LMU_Data").ToString();
        fixed (byte* p = _data)
        {
            r.AppendLine($"game version: {*(int*)(p + 64)}, cars: {p[TelemetryAt]}, player at: {p[TelemetryAt + 1]}, has car: {p[TelemetryAt + 2]}");
            var i = (LmuScoringInfo*)(p + InfoAt);
            r.AppendLine($"session {i->Session}, phase {i->GamePhase}, yellow {i->YellowState}, sectors {i->SectorFlag[0]}/{i->SectorFlag[1]}/{i->SectorFlag[2]}, driving {i->InRealtime}, cars {i->NumVehicles}");
            r.AppendLine($"clock {i->CurrentET:0.0} of {i->EndET:0.0}, remaining {i->TimeRemaining:0.0}, max laps {i->MaxLaps}, track {i->LapDist:0} m, {Text(i->TrackName, 64)}");
            var cars = (LmuVehicle*)(p + CarsAt);
            for (int k = 0; k < Math.Clamp(i->NumVehicles, 0, MaxCars); k++)
            {
                var c = cars + k;
                r.AppendLine($"  car {c->Id}{(c->IsPlayer != 0 ? " (you)" : "")}: P{c->Place} {Text(c->VehicleClass, 32)}, laps {c->TotalLaps}, behind leader {c->TimeBehindLeader:0.0} s / {c->LapsBehindLeader}, last {c->LastLap:0.000}, best {c->BestLap:0.000}, pit {c->PitState}/{c->InPits}, flag {c->Flag}, garage {c->InGarage}");
            }
            int at = p[TelemetryAt + 1];
            if (at < MaxCars)
            {
                byte* raw = p + FirstTelemetry + at * sizeof(LmuTelemetry);
                var t = (LmuTelemetry*)raw;
                r.AppendLine($"car: {Text(t->VehicleModel, 30)} | {Text(t->VehicleName, 64)}, rpm {t->EngineRpm:0} / {t->EngineMaxRpm:0}, gear {t->Gear}, lap {t->LapNumber}");
                r.AppendLine($"fuel {t->Fuel:0.000} of {t->FuelCapacity:0.0}, energy {t->VirtualEnergy:0.0000}, charge {t->StateOfCharge:0.00}, delta {t->DeltaBest:0.000}");
                r.AppendLine($"rear bias {t->RearBrakeBias:0.0000}, migration {t->Migration}/{t->MigrationMax}, tc {t->Tc}/{t->TcMax}, cut {t->TcCut}/{t->TcCutMax}, slip {t->TcSlip}/{t->TcSlipMax}, abs {t->Abs}/{t->AbsMax}, map {t->MotorMap}/{t->MotorMapMax}, bars {t->FrontBar}/{t->FrontBarMax} {t->RearBar}/{t->RearBarMax}");
                r.AppendLine($"limiter {t->SpeedLimiter} active {t->LimiterActive}, lights {t->Headlights}, wipers {t->WiperState}");
                foreach (var (name, w) in new[] { ("FL", t->FrontLeft), ("FR", t->FrontRight), ("RL", t->RearLeft), ("RR", t->RearRight) })
                    r.AppendLine($"  {name}: surface {w.Temperature[0] - 273.15:0}/{w.Temperature[1] - 273.15:0}/{w.Temperature[2] - 273.15:0}, carcass {w.CarcassTemperature - 273.15:0.0}, inner {w.InnerLayerTemperature[1] - 273.15:0.0}, best at {w.OptimalTemp:0.0}, {w.Pressure:0.0} kPa, tread {w.Wear:0.000}, brake {w.BrakeTemp:0}, compound {w.CompoundType}, flat {w.Flat}, off {w.Detached}");
                r.AppendLine("raw car data: " + Convert.ToBase64String(new ReadOnlySpan<byte>(raw, sizeof(LmuTelemetry))));
            }
        }
        return r.ToString();
    }
}
