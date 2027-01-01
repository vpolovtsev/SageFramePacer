// SAGE Unlocked - TheeHorse 2026
// GPL v3 or later, see LICENSE. https://github.com/TheeHorse/SAGE-Unlocked
// Modified for SageFramePacer in 2026–2027. See docs/Timing.md.
using SageFramePacer;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Program
{
    public const string Version = Release.Version;
    const uint ImageBase = 0x400000;

    // called from inside the game (dll/proxy.c)
    internal static int InProcess(string dir)
    {
        int r = Patch(Process.GetCurrentProcess().MainModule.FileName, dir);
        // particle shaders
        if (r == 1 && pfxShaderGame)
        {
            string err;
            try { err = D3DHook.Install(dir, PfxSlack(patchFps)); } catch (Exception e) { err = e.Message; }
            AppendLog(dir, err == null ? "particle shaders: hooked\r\n" : "particle shaders: not hooked, " + err + "\r\n");
        }
        if (r == 1 && enableSteamP2P && patchGame != null && patchGame.HasMultiplayer)
        {
            string p2pErr;
            try { p2pErr = SteamP2PRuntime.Install(dir, patchGame); } catch (Exception e) { p2pErr = e.Message; }
            if (p2pErr != null) AppendLog(dir, "steam p2p: install error, " + p2pErr + "\r\n");
        }
        return r;
    }

    static int patchFps;   // for the particle shader edit, set by ApplyPatches
    static bool clockFixed;   // the effect clock runs at real speed (PatchClock)
    static Game patchGame;
    static bool enableSteamP2P;

    // how far past its lifetime a gpu particle stays
    static float PfxSlack(int fps) { return clockFixed ? 1f - 15f / fps : 1f - 30f / fps; }

    // effect clock
    class ClockSites { public uint Add, CatchUp, Clock; public bool Cnc3; }

    static ClockSites FindClockAdvance(byte[] img, uint render)
    {
        Func<uint, uint> dw = va => BitConverter.ToUInt32(img, (int)(va - ImageBase));
        uint init = FindUnique(img, "B8 E8 03 00 00 33 D2 F7 35 ?? ?? ?? ?? A3 ?? ?? ?? ?? C3");
        if (init == 0 || dw(init + 9) != render) return null;
        uint frameMs = dw(init + 14);
        uint add = FindUnique(img, "A1 ?? ?? ?? ?? 03 05 ?? ?? ?? ?? 50 A3 ?? ?? ?? ?? E8");
        if (add == 0) return null;
        uint clock = dw(add + 1);
        if (dw(add + 7) != frameMs || dw(add + 13) != clock) return null;
        uint cu = FindUnique(img, "8B 0D ?? ?? ?? ?? A1 ?? ?? ?? ?? 0F AF CE 03 C1 50 A3");
        if (cu != 0 && dw(cu + 2) == frameMs && dw(cu + 7) == clock && dw(cu + 18) == clock)
            return new ClockSites { Add = add + 5, CatchUp = cu, Clock = clock };
        cu = FindUnique(img, "A1 ?? ?? ?? ?? 0F AF C6 01 05 ?? ?? ?? ?? FF 35");
        if (cu != 0 && dw(cu + 1) == frameMs && dw(cu + 10) == clock && dw(cu + 16) == clock)
            return new ClockSites { Add = add + 5, CatchUp = cu, Clock = clock, Cnc3 = true };
        return null;
    }

    // The game already controls when the client clock should advance. Supply
    // the measured step at that point, keeping pause and cutscenes in charge.
    static void PatchClock(ClockSites c, uint deltaMs)
    {
        Write(c.Add + 2, BitConverter.GetBytes(deltaMs));
        // The second path is also the ordinary single-player clock. Its
        // client frame difference is zero while paused and one on a draw.
        Write(c.CatchUp + (c.Cnc3 ? 1u : 2u), BitConverter.GetBytes(deltaMs));
    }
    static bool pfxShaderGame;   // RA3 and Uprising have the Direct3D 9 import

    static FrameRuntime timing;
    static uint newTickFlag, modeCheckFn;   // batches: the "new tick?" flag and the engine function

    static void AppendLog(string dir, string text)
    {

        try { File.AppendAllText(Path.Combine(dir, LogName), text); } catch { }
    }

    static int Patch(string exe, string dir)
    {
        try
        {
            string ini = Path.Combine(dir, Game.Settings);
            Options options = Options.Read(ini);
            Game game = options.Game;
            patchGame = game;
            enableSteamP2P = options.SteamP2P;
            byte[] bytes = File.ReadAllBytes(exe);
            bool laa;
            if (!game.Matches(exe, bytes, out laa) || Process.GetCurrentProcess().MainModule.BaseAddress.ToInt64() != ImageBase)
                throw new NotSupportedException("Unsupported build of " + game.Title);
            byte[] img = MapImage(bytes);
            uint render = FindRenderFps(img);
            List<uint> pacing = FindPacingSites(img, render, render - 4);
            if (pacing.Count == 0 || pacing.Any(va => BitConverter.ToUInt32(Read(va, 4), 0)
                != BitConverter.ToUInt32(img, (int)(va - ImageBase))))
                throw new InvalidOperationException("The game's timing has already been modified.");
            timing = new FrameRuntime(options, dir);
            ApplyPatches(img, FrameRuntime.ReferenceRate);
            CommitGameTiming(img);
            timing.StartSettingsMonitor();
            WriteLog(dir, DateTime.Now + "  SageFramePacer " + Version + "  " + game.Title + " " + game.Version +
                "  FPS=" + FrameRate.Format(options.Cap) + "  Zoom=" + CameraZoom.Format(options.Zoom) + (laa ? "  LAA=on" : "") + "\r\n" + found + "\r\n" + patched + "\r\n");
            return 1;
        }
        catch (Exception e)
        {
            WriteLog(dir, DateTime.Now + "  SageFramePacer " + Version + " failed: " + e + "\r\n");
            return 0;
        }
    }

    const string LogName = Game.Log;
    static void WriteLog(string dir, string text)
    {
        try { File.WriteAllText(Path.Combine(dir, LogName), text); } catch { }
    }

    static string found = "", patched = "";

    static void ApplyPatches(byte[] img, int fps)
    {
        newTickFlag = 0; modeCheckFn = 0;
        uint render = FindRenderFps(img);
        List<uint> sites = FindPacingSites(img, render, render - 4);

        uint pfxSim, pfxSite = FindParticleSim(img, out pfxSim);
        uint modelStep = FindModelTransitionStep(img);
        List<uint> anim2d = FindAnim2DFrameReads(img);
        uint unpack = FindUnpackProgress(img);
        bool limiterRA3;
        uint limiter = FindLimiterRounding(img, out limiterRA3);
        uint scrollFunc, scrollSlot = FindScrollBySlot(img, out scrollFunc);
        List<uint> fades = FindFadeFrameReads(img);

        List<uint> interpWindow = FindInterpWindow(img);
        SchedSite schedSite = FindScheduler(img);
        if (schedSite != null) FindFastForward(img, schedSite);
        bool sched = schedSite != null;
        HeldCamera held = FindHeldCamera(img);
        ZoomSites zoom = FindZoomSites(img, patchGame);
        Cnc3Fx fx = FindCnc3Fx(img, modelStep);
        TracerSites tracers = FindTracers(img);   // tw/kw

        uint envUpdate = FindUnique(img, EnvUpdatePattern);   // tw/kw
        uint trailLock = FindTrailLock(img);
        SwaySite sway = FindSway(img);
        Cnc3SwaySite sway3 = sway == null ? FindCnc3Sway(img) : null;   // tw/kw
        uint stream = FindStreamUpdate(img);
        uint audioFn, audioSlot = FindAudioUpdateSlot(img, out audioFn);
        FloatTextSites floatText = FindFloatingText(img);
        List<uint> fpsFrames = FindFpsFrameReads(img, render, sites);
        RadarFade radarFade = FindRadarFade(img);
        List<uint> drawFade = FindDrawableFadeFps(img, render);
        List<uint> elapsed = FindElapsedSites(img);
        // the radar fade runs on the 30hz frame with the stock 30 fps hold
        if (radarFade != null) fpsFrames.RemoveAll(a => a >= radarFade.Fn && a < radarFade.Fn + 0x80);
        Blinks blinks = FindBlinks(img);
        PulseSite pulse = FindPulse(img);
        GlowSite glow = FindGlow(img, pulse);
        PfxCull pfxCull = FindPfxCull(img, render);
        ClockSites clock = FindClockAdvance(img, render);
        TurretSite turretSite = FindTurretInterp(img);
        ToppleSite topple = FindTopple(img);
        uint d3dPresent = FindUnique(img, Cnc3EndScenePattern);
        uint d3dResSwp = FindUnique(img, Cnc3SetDeviceResSwpPattern);
        Cnc3ResetSite d3dReset = FindCnc3ResetDevice(img);
        uint d3dMode = FindUnique(img, Cnc3FindDisplayModePattern);

        if (pfxSite == 0 && fx.PfxSite != 0) { pfxSite = fx.PfxSite; pfxSim = fx.PfxSim; }   // tw / kw
        // for the log: which fixes this exe has, so reports from unknown builds say what's missing
        var have = new[] {
            new { n = "sched", ok = schedSite != null }, new { n = "ffwd", ok = schedSite != null && schedSite.FfGlobal != 0 }, new { n = "scroll", ok = scrollSlot != 0 }, new { n = "camerakeys", ok = held != null },
            new { n = "zoom", ok = zoom != null },
            new { n = "interp", ok = interpWindow.Count > 0 }, new { n = "limiter", ok = limiter != 0 }, new { n = "construction", ok = unpack != 0 },
            new { n = "anim2d", ok = anim2d.Count > 0 }, new { n = "models", ok = modelStep != 0 }, new { n = "particles", ok = pfxSite != 0 },
            new { n = "fades", ok = fades.Count > 0 || fx.Fades.Count > 0 },
            new { n = "camsteps", ok = fx.CameraStep != 0 }, new { n = "fxframes", ok = fx.Frame5.Count > 0 }, new { n = "throb", ok = fx.Throb != 0 },
            new { n = "shake", ok = fx.Shake != 0 }, new { n = "traillock", ok = trailLock != 0 }, new { n = "sway", ok = sway != null || sway3 != null }, new { n = "stream", ok = stream != 0 }, new { n = "audio", ok = audioSlot != 0 }, new { n = "floattext", ok = floatText != null }, new { n = "fpsframes", ok = fpsFrames.Count > 0 }, new { n = "blinks", ok = blinks.Sites.Count > 0 }, new { n = "tint", ok = blinks.Tint.Count > 0 }, new { n = "modeltimer", ok = blinks.TimerUpdate != 0 }, new { n = "glow", ok = glow != null }, new { n = "pfxcull", ok = pfxCull != null }, new { n = "clock", ok = clock != null }, new { n = "radarfade", ok = radarFade != null }, new { n = "drawfade", ok = drawFade.Count > 0 }, new { n = "fxdelays", ok = elapsed.Count > 0 }, new { n = "pulse", ok = pulse != null }, new { n = "turrets", ok = turretSite != null }, new { n = "topple", ok = topple != null }, new { n = "tracers", ok = tracers != null }, new { n = "envgate", ok = envUpdate != 0 },
            new { n = "d3dpresent", ok = d3dPresent != 0 }, new { n = "d3dres", ok = d3dResSwp != 0 }, new { n = "d3dreset", ok = d3dReset != null }, new { n = "d3dmode", ok = d3dMode != 0 } };
        found = "found: " + string.Join(" ", have.Where(h => h.ok).Select(h => h.n)) + " | missing: " + string.Join(" ", have.Where(h => !h.ok).Select(h => h.n));

        if (!sched || limiter == 0 || clock == null || sites.Count == 0)
            throw new InvalidOperationException("Missing required timing function. " + found);
        IntPtr mem = Alloc(0x2000);
        if (mem == IntPtr.Zero) throw new Exception("couldn't allocate patch memory");
        patchMem = (uint)mem; patchMemSize = 0x2000; memWrites.Clear(); memOverlaps.Clear();
        Write((uint)mem, BitConverter.GetBytes(fps));
        timing.Attach(mem, (IntPtr)clock.Clock);
        if (sched)
        {
            // scheduler does the timing now
            List<uint> ratio = sites.Where(s => IsPhaseRatioSite(img, s)).ToList();
            int logicFps = BitConverter.ToInt32(img, (int)(render - 4 - ImageBase));
            if (logicFps <= 0 || logicFps > 30) logicFps = 15;
            // only the dispatcher's read gets the stock ratio
            List<uint> modeCheck = ratio.Where(s => img[(int)(s - 1 - ImageBase)] == 0xA1 && (img[(int)(s - 2 - ImageBase)] == 0xCC || IsCallTarget(img, s - 1))).ToList();
            Write((uint)mem + 0x90, BitConverter.GetBytes(Math.Max(fps, 90)));
            Write((uint)mem + 0x94, BitConverter.GetBytes(2 * logicFps));
            if (modeCheck.Count == 1 && img[(int)(modeCheck[0] - 1 - ImageBase)] == 0xA1)
            {
                newTickFlag = (uint)mem + 0x1180;
                var nt = new Asm((uint)mem + 0x1140);
                nt.E(0x33, 0xC0, 0xA0); nt.D(newTickFlag); nt.E(0xC3);   // xor eax,eax / mov al,[flag] / ret
                Write((uint)mem + 0x1140, nt.Done(0x40));
                Write(newTickFlag, new byte[4]);
                uint fn = modeCheck[0] - 1;
                Write(fn, new byte[] { 0xE9 }.Concat(BitConverter.GetBytes((uint)mem + 0x1140 - (fn + 5))).ToArray());
                modeCheckFn = fn;
            }
            else Redirect(modeCheck, (uint)mem + 0x90);
            Redirect(ratio.Except(modeCheck).ToList(), (uint)mem + 0x94);
            Redirect(sites.Except(ratio).ToList(), (uint)mem);
        }
        else Redirect(sites, (uint)mem);

        if (fades.Count > 0) PatchFadeFrameReads(img, fades, (uint)mem, (uint)mem + 0x440);
        if (scrollSlot != 0) PatchScrollBy(scrollSlot, scrollFunc, fps, (uint)mem + 0x4F0, (uint)mem + 0x4F8, (uint)mem + 0x3C0);
        if (interpWindow.Count > 0) PatchInterpWindow(interpWindow);
        if (zoom != null) PatchZoomLimit(img, zoom, (uint)mem + FrameRuntime.MaxZoomFactor, (uint)mem + 0x1900);
        if (held != null) PatchHeldCamera(img, held, fps, (uint)mem + 0xC00, (uint)mem + 0xC40);
        PatchScheduler(img, schedSite, (uint)mem, (uint)mem, true);
        DisableWholeMsLimiter(limiter, limiterRA3);
        if (unpack != 0) PatchUnpack(img, unpack, (uint)mem + 0x200, sched ? (uint)mem + 0x3C : 0, (uint)mem + 0x4E0);   // construction
        if (anim2d.Count > 0) PatchAnim2D(img, anim2d, (uint)mem, (uint)mem + 0x100);
        Write((uint)mem + 0x10, BitConverter.GetBytes(1f / fps));   // 1/fps: model, camera and laser steps
        // smooth tracers replace the 30hz tracer gate (the reset still gets the 30hz frame)
        bool smoothTracers = tracers != null && fx.TracerUpdate == tracers.Gate;
        uint tracerGate = fx.TracerUpdate;
        if (smoothTracers) fx.TracerUpdate = 0;
        PatchCnc3Fx(fx, fps, (uint)mem, (uint)mem + 0x10, (uint)mem + 0xD00, (uint)mem + 0xD40);
        fx.TracerUpdate = tracerGate;
        if (smoothTracers) PatchTracers(tracers, fps, (uint)mem, (uint)mem + 0x1680);   // +1680h..+1710h
        if (trailLock != 0) PatchTrailLock(trailLock, (uint)mem + 0xE00);
        if (sway != null) PatchSway(img, sway, (uint)mem, (uint)mem + 0xE40);
        if (sway3 != null) PatchCnc3Sway(img, sway3, (uint)mem, (uint)mem + 0x1300);
        if (fpsFrames.Count > 0) Redirect(fpsFrames, (uint)mem + FrameRuntime.MeasuredRate);
        if (pulse != null) PatchPulse(pulse, (uint)mem, (uint)mem + 0xB20);
        if (topple != null) PatchTopple(topple, (uint)mem + 0xBA0);

        if (turretSite != null && sched) PatchTurretInterp(img, turretSite, schedSite, (uint)mem + 0xB80, (uint)mem + 0xD48, true);
        if ((blinks.Sites.Count > 0 || blinks.Tint.Count > 0 || blinks.TimerUpdate != 0)) PatchBlinks(blinks, (uint)mem, (uint)mem + 0xB00, (uint)mem + 0x1260);
        if (stream != 0) PatchStreamUpdate(img, stream, (uint)mem, (uint)mem + 0x1100);
        if (audioSlot != 0) PatchAudioUpdate(audioSlot, audioFn, fps, (uint)mem, (uint)mem + 0x11C0, (uint)mem + 0x1200);
        if (floatText != null) PatchFloatingText(floatText, (uint)mem, (uint)mem + 0x1240);
        if (drawFade.Count > 0) Redirect(drawFade, (uint)mem + FrameRuntime.MeasuredRate);
        if (glow != null) PatchGlow(img, glow, (uint)mem, (uint)mem + 0x1560);   // +1560h..+15C0h
        if (elapsed.Count > 0) PatchElapsedSites(img, elapsed, (uint)mem + FrameRuntime.MeasuredRate, (uint)mem + 0x1500);   // +1500h..+1560h
        if (radarFade != null) PatchRadarFade(radarFade, (uint)mem, (uint)mem + 0x14A0);   // +14A0h..+1500h
        if (envUpdate != 0) { uint cl = FindClient(img); if (cl != 0) PatchEnvGate(envUpdate, cl, (uint)mem, (uint)mem + 0x1800); }   // +1800h..+1840h
        if (d3dPresent != 0) PatchCnc3EndScene(d3dPresent);
        if (d3dResSwp != 0) Write(d3dResSwp + 0x12, new byte[] { 0x00 });
        if (d3dReset != null) PatchCnc3ResetDevice(d3dReset, (uint)mem + 0x1880);   // +1880h..+18D0h
        if (d3dMode != 0) Write(d3dMode + 0x0D, new byte[] { 0x00 });
        if (modelStep != 0) Redirect(new List<uint> { modelStep }, (uint)mem + 0x10);   // 1/fps instead of 1/30
        if (pfxSite != 0) ThrottleParticles(pfxSite, pfxSim, (uint)mem, (uint)mem + 8, (uint)mem + 0x40);
        clockFixed = clock != null;
        if (clockFixed) PatchClock(clock, (uint)mem + FrameRuntime.DeltaMs);
        // pfxcull: the expired-particle removal reads the time minus the particle shader's slack
        if (pfxCull != null)
        {
            uint stub = (uint)mem + 0x15C0;
            var s = new Asm(stub);
            s.E(0xA1); s.D(pfxCull.Time); s.E(0x2D); s.D((uint)Math.Ceiling(PfxSlack(fps) * 1000 / 30)); s.E(0xC3);
            Write(stub, s.Done(0x10));
            Write(pfxCull.Site, new byte[] { 0xE8 }.Concat(BitConverter.GetBytes(stub - (pfxCull.Site + 5))).ToArray());   // call stub
        }
        patchFps = fps; pfxShaderGame = limiterRA3 && pfxCull != null;

        if (memOverlaps.Count != 0)
            throw new InvalidOperationException("Overlapping timing data: " + string.Join(", ", memOverlaps.Distinct()));

        // where everything went, so a crash address in the log can be matched to a fix
        Func<IEnumerable<uint>, string> hex = l => string.Join(" ", l.Where(a => a != 0).Select(a => "0x" + a.ToString("X")));
        patched = "patch memory 0x" + ((uint)mem).ToString("X") + "-0x" + ((uint)mem + patchMemSize - 1).ToString("X") +
            "\r\nsites: fps " + hex(sites) + " | fades " + hex(fades) + " | anim2d " + hex(anim2d) + " | construction " + hex(new[] { unpack }) +
            " | limiter " + hex(new[] { limiter }) + " | scroll " + hex(new[] { scrollSlot }) +
            " | interp " + hex(interpWindow) + " | models " + hex(new[] { modelStep }) + " | particles " + hex(new[] { pfxSite }) +
            (schedSite != null ? " | sched " + hex(new[] { schedSite.Advance, schedSite.Exit }) : "") +
            (modeCheckFn != 0 ? " | newtick " + hex(new[] { modeCheckFn }) : "") +
            (schedSite != null && schedSite.FfGlobal != 0 ? " | ffwd 0x" + schedSite.FfGlobal.ToString("X") + "+" + schedSite.FfOff.ToString("X") : "") +
            (zoom != null ? " | zoom " + hex(zoom.MaxReads) + " | farplane " + hex(new[] { zoom.FarPlane }) : "") +
            (zoom != null && zoom.Cnc3 ? " | wheel " + hex(new[] { zoom.WheelBounds, zoom.WheelPosition }) : "") +
            (held != null ? " | camerakeys " + hex(new[] { held.ZoomIn, held.ZoomOut, held.Rotate }) : "") +
            (trailLock != 0 ? " | traillock " + hex(new[] { trailLock }) : "") +
            (sway != null ? " | sway " + hex(new[] { sway.Guard }) : "") + (sway3 != null ? " | sway " + hex(new[] { sway3.Guard }) : "") +
            (stream != 0 ? " | stream " + hex(new[] { stream }) : "") +
            (audioSlot != 0 ? " | audio " + hex(new[] { audioSlot, audioFn }) : "") +
            (floatText != null ? " | floattext " + hex(new[] { floatText.Add, floatText.Update }) : "") +
            (fpsFrames.Count > 0 ? " | fpsframes " + hex(fpsFrames) : "") + (radarFade != null ? " | radarfade " + hex(new[] { radarFade.Call, radarFade.Site }) : "") + (drawFade.Count > 0 ? " | drawfade " + hex(drawFade) : "") + (elapsed.Count > 0 ? " | fxdelays " + hex(elapsed) : "") + (glow != null ? " | glow " + hex(new[] { glow.Fn }) : "") + (pfxCull != null ? " | pfxcull " + hex(new[] { pfxCull.Site, pfxCull.Time }) : "") + (tracers != null ? " | tracers " + hex(new[] { tracers.Gate, tracers.Spawn, tracers.Step, tracers.Spacing, tracers.Bullet }) : "") + (envUpdate != 0 ? " | envgate " + hex(new[] { envUpdate }) : "") +
            (blinks.Sites.Count > 0 ? " | blinks " + hex(blinks.Sites) : "") +
            (blinks.Tint.Count > 0 ? " | tint " + hex(blinks.Tint.Concat(new[] { blinks.TintInstall9 }).Concat(blinks.TintLen)) : "") +
            (blinks.TimerUpdate != 0 ? " | modeltimer " + hex(new[] { blinks.TimerInit, blinks.TimerUpdate }) : "") +
            (pulse != null ? " | pulse " + hex(new[] { pulse.Call, pulse.Sine }) : "") +
            (turretSite != null ? " | turrets " + hex(new[] { turretSite.Site }) : "") +
            (topple != null ? " | topple " + hex(new[] { topple.Hook }) : "") +

            " | fx " + hex(fx.Frame5.Concat(new[] { fx.TracerUpdate, fx.CameraStep, fx.LaserStep, fx.Throb, fx.Shake })) +
            (fx.Fades.Count > 0 ? " | cnc3 fades " + hex(fx.Fades.Concat(new[] { fx.PulseSet, fx.PulseUpdate })) : "") +
            (d3dPresent != 0 || d3dResSwp != 0 || d3dReset != null || d3dMode != 0
                ? " | d3d4k " + hex(new[] {
                    d3dPresent != 0 ? d3dPresent + 0x5C : 0,
                    d3dResSwp != 0 ? d3dResSwp + 0x12 : 0,
                    d3dReset != null ? d3dReset.Site + 0x07 : 0,
                    d3dReset != null ? d3dReset.Site + 0x50 : 0,
                    d3dMode != 0 ? d3dMode + 0x0D : 0 })
                : "");

    }


    static void Redirect(List<uint> operands, uint target)
    {
        byte[] addr = BitConverter.GetBytes(target);
        foreach (uint va in operands)
        {
            Write(va, addr);
        }
    }



    // ---- signatures ---- -1 = wildcard

    // mov eax,1000 / xor edx,edx / div [render_fps] / mov [frame_ms],eax
    static readonly int[] FrameMsSig = { 0xB8, 0xE8, 0x03, 0x00, 0x00, 0x33, 0xD2, 0xF7, 0x35, -1, -1, -1, -1, 0xA3 };

    static uint FindRenderFps(byte[] img)
    {
        var hits = Scan(img, FrameMsSig);
        if (hits.Count != 1) throw new Exception("Unsupported game build (frame limiter not found).");
        return BitConverter.ToUInt32(img, hits[0] + 9);
    }

    // reads of render_fps that do frame pacing
    static List<uint> FindPacingSites(byte[] img, uint r, uint l)
    {
        int end = TextEnd(img);
        byte[] R = BitConverter.GetBytes(r), L = BitConverter.GetBytes(l);
        Func<int, byte[], bool> at = (i, b) => img[i] == b[0] && img[i + 1] == b[1] && img[i + 2] == b[2] && img[i + 3] == b[3];
        var sites = new List<uint>();
        int tick = 0, ms64k = 0, objRate = -1, objHits = 0;
        // right after the div [logic]: cmp reg,6 or push 6 ... cmp reg,reg
        Func<int, bool> cmp6 = s =>
        {
            bool push6 = false;
            for (int k = s; k < s + 12; k++)
            {
                if (img[k] == 0x83 && img[k + 1] >= 0xF8 && img[k + 2] == 0x06) return true;
                if (img[k] == 0x6A && img[k + 1] == 0x06) push6 = true;
                if (push6 && img[k] == 0x3B) return true;
            }
            return false;
        };

        for (int i = 0x1002; i < end - 32; i++)
        {
            if (!at(i, R)) continue;
            uint va = ImageBase + (uint)i;

            // limiter: mov eax,1000 / xor edx,edx / div [fps]
            if (img[i - 9] == 0xB8 && img[i - 8] == 0xE8 && img[i - 7] == 0x03 && img[i - 2] == 0xF7 && img[i - 1] == 0x35)
            { sites.Add(va); continue; }

            // frames per tick: mov eax,[fps] / xor edx,edx / div [logic], then cmp with 6
            if (img[i - 1] == 0xA1 && img[i + 4] == 0x33 && img[i + 5] == 0xD2 && img[i + 6] == 0xF7 && img[i + 7] == 0x35 && at(i + 8, L))
            {
                if (cmp6(i + 12)) { sites.Add(va); tick++; }
                continue;
            }

            // same thing split up
            if (img[i - 1] == 0xA1 && img[i + 4] == 0xE9)
            {
                long t = i + 9L + BitConverter.ToInt32(img, i + 5);
                if (t > 0x1000 && t < end - 32 && img[t] == 0x33 && img[t + 1] == 0xD2 && img[t + 2] == 0xF7 && img[t + 3] == 0x35
                    && at((int)t + 4, L) && cmp6((int)t + 8))
                { sites.Add(va); tick++; }
                continue;
            }

            // mov reg,[fps] ... mov eax,64000
            if (img[i - 2] == 0x8B && (img[i - 1] & 0xC7) == 0x05)
            {
                for (int k = i + 4; k < i + 24; k++)
                    if (img[k] == 0xB8 && img[k + 1] == 0x00 && img[k + 2] == 0xFA && img[k + 3] == 0 && img[k + 4] == 0)
                    { sites.Add(va); ms64k++; break; }
                continue;
            }

            // static init: push ecx / mov eax,[fps] / fild [fps]
            if (img[i - 2] == 0x51 && img[i - 1] == 0xA1 && img[i + 4] == 0xDB && img[i + 5] == 0x05 && at(i + 6, R)
                && img[i + 10] == 0x85 && img[i + 12] == 0x7D && img[i + 14] == 0xD8 && img[i + 15] == 0x05)
            {
                byte op1 = img[i + 20], op2 = img[i + 21];
                if ((op1 == 0xD8 && op2 == 0x3D) || (op1 == 0xD9 && op2 == 0x1D)) sites.Add(va + 6);
                continue;
            }

            // ctor: mov eax,[fps] / mov [esi+x],eax
            if (img[i - 1] == 0xA1 && img[i + 4] == 0x89 && img[i + 5] == 0x86 && img[i + 8] == 0 && img[i + 9] == 0)
            { objRate = i; objHits++; }
        }
        if (objHits == 1) sites.Add(ImageBase + (uint)objRate);

        if (!sites.Any(s => BitConverter.ToUInt32(img, (int)(s - ImageBase)) == r && img[(int)(s - ImageBase) - 9] == 0xB8))
            throw new Exception("Unsupported game build (frame limiter not found).");
        if (tick < 2)
            throw new Exception("Unsupported game build (main loop not found).");
        sites.Sort();
        return sites;
    }

    // all the other render_fps reads

    static uint FindModelTransitionStep(byte[] img)
    {
        int end = TextEnd(img);
        uint hit = 0; int count = 0;
        for (int i = 0x1010; i < end - 8; i++)
        {
            if (img[i] != 0xF3 || img[i + 1] != 0x0F || img[i + 2] != 0x58 || img[i + 3] != 0x05) continue;   // addss xmm0,[m32]
            uint addr = BitConverter.ToUInt32(img, i + 4);
            int off = (int)(addr - ImageBase);
            if (off < 0 || off + 4 > img.Length || BitConverter.ToUInt32(img, off) != 0x3D088889) continue;    // 1/30f
            if (img[i - 8] != 0xF3 || img[i - 7] != 0x0F || img[i - 6] != 0x10) continue;                        // movss xmm0,[reg+disp32]
            if (!(img[i - 10] == 0xFF && img[i - 9] == 0xD0) && !(img[i - 11] == 0xFF && img[i - 10] == 0x50)) continue;  // call eax / call [eax+x]
            hit = ImageBase + (uint)i + 4; count++;
        }
        return count == 1 ? hit : 0;
    }

    // 2d sprite anims count drawn frames
    static List<uint> FindAnim2DFrameReads(byte[] img)
    {
        int end = TextEnd(img);
        var list = new List<uint>();
        for (int i = 0x1000; i < end - 16; i++)
        {
            // mov r,[r+74h] / (add esp,x) / call r
            if (img[i] != 0x8B || (img[i + 1] & 0xC0) != 0x40 || img[i + 2] != 0x74) continue;
            int dst = (img[i + 1] >> 3) & 7;
            int c = i + 3;
            if (img[c] == 0x83 && img[c + 1] == 0xC4) c += 3;
            if (img[c] != 0xFF || img[c + 1] != (0xD0 | dst)) continue;
            int n = c + 2;
            bool set = img[n] == 0x89 && img[n + 1] == 0x46 && img[n + 2] == 0x08;                                  // mov [esi+8],eax
            bool upd = img[n] == 0x2B && img[n + 1] == 0x46 && img[n + 2] == 0x08 && img[n + 3] == 0x3B && img[n + 4] == 0x46 && img[n + 5] == 0x18;
            if (!set && !upd) continue;
            // the stub calls getFrame on ecx itself
            bool fromClient = img[i - 8] == 0x8B && img[i - 7] == 0x0D && img[i - 2] == 0x8B && (img[i - 1] & 0xC7) == 0x01
                              && ((img[i - 1] >> 3) & 7) == (img[i + 1] & 7);
            if (!fromClient) return new List<uint>();
            list.Add(ImageBase + (uint)i);
        }
        // and the same client object at every site
        if (list.Select(va => BitConverter.ToUInt32(img, (int)(va - ImageBase) - 6)).Distinct().Count() > 1) return new List<uint>();
        return list;
    }

    // Only known time values use this clock. Keep actual draw counters for
    // per-draw work, especially transform interpolation and tracer updates.
    static void WriteArtClock(uint at, uint data, bool roundUp)
    {
        var read = new Asm(at);
        read.E(0xA1); read.D(data + (uint)(roundUp ? FrameRuntime.ArtCeil : FrameRuntime.ArtFrame)); read.E(0xC3);
        Write(at, read.Done(0x10));
    }

    static void WhenArtAdvances(Asm part, uint data, string label)
    {
        part.E(0x83, 0x3D); part.D(data + FrameRuntime.ArtChanged); part.E(0x00);
        part.J(0x75, label);
    }

    static void PatchAnim2D(byte[] img, List<uint> sites, uint fpsVa, uint stubVa)
    {
        Func<uint, byte[]> u = BitConverter.GetBytes;
        WriteArtClock(stubVa, fpsVa, true);
        foreach (uint site in sites)
        {
            // keep the add esp if there is one
            int o = (int)(site - ImageBase);
            var code = new List<byte>();
            if (img[o + 3] == 0x83 && img[o + 4] == 0xC4) code.AddRange(new byte[] { 0x83, 0xC4, img[o + 5] });
            code.Add(0xE8);
            code.AddRange(u(stubVa - (site + (uint)code.Count + 4)));
            Write(site, code.ToArray());
        }
    }

    // limiter truncates to whole ms
    const string LimiterPatternRA3 = "D8 3D ?? ?? ?? ?? 2B 05 ?? ?? ?? ?? A3 ?? ?? ?? ?? D9 6C 24 14 DF 7C 24 14 8B 74 24 14 3B C6";
    const string LimiterPatternCnc3 = "3B C8 76 07 C6 05 ?? ?? ?? ?? 00 80 3D ?? ?? ?? ?? 00 74 69 E8 ?? ?? ?? ?? DB 86 64 01 00 00 8B D8 D8 0D ?? ?? ?? ?? D8 3D ?? ?? ?? ?? E8";

    static uint FindUnique(byte[] img, string pattern)
    {
        int[] pat = pattern.Split(' ').Select(t => t == "??" ? -1 : Convert.ToInt32(t, 16)).ToArray();
        int end = TextEnd(img), found = -1;
        for (int i = 0x1000; i < end - pat.Length; i++)
        {
            int j = 0;
            while (j < pat.Length && (pat[j] < 0 || img[i + j] == pat[j])) j++;
            if (j < pat.Length) continue;
            if (found >= 0) return 0;
            found = i;
        }
        return found < 0 ? 0 : ImageBase + (uint)found;
    }

    static uint FindLimiterRounding(byte[] img, out bool ra3Style)
    {
        uint m = FindUnique(img, LimiterPatternRA3);
        ra3Style = m != 0;
        if (m != 0) return m + 0x15;
        m = FindUnique(img, LimiterPatternCnc3);
        return m != 0 ? m + 45 : 0;
    }

    // The scheduler now waits on the QPC deadline. Keep the game's FPU
    // stack balanced and pass a zero additional wait to its integer limiter.
    static void DisableWholeMsLimiter(uint site, bool ra3Style)
    {
        Write(site, ra3Style
            ? new byte[] { 0xDD, 0xD8, 0x33, 0xF6, 0x90, 0x90, 0x90, 0x90 }
            : new byte[] { 0xDD, 0xD8, 0x33, 0xC0, 0x90 });
    }

    // fades
    static readonly string[] FadeFramePatterns = {
        "8B 0D ?? ?? ?? ?? 8B 01 8B 50 74 FF D2 89 86 38 03 00 00",
        "8B 0D ?? ?? ?? ?? 8B 11 8B 42 74 FF D0 89 86 38 03 00 00",
        "8B 0D ?? ?? ?? ?? 8B 01 8B 50 74 FF D2 8B 96 FC 01 00 00 8B C8 2B 8E 38 03 00 00" };

    static List<uint> FindFadeFrameReads(byte[] img)
    {
        var list = new List<uint>();
        int end = TextEnd(img);
        foreach (string pattern in FadeFramePatterns)
        {
            int[] pat = pattern.Split(' ').Select(t => t == "??" ? -1 : Convert.ToInt32(t, 16)).ToArray();
            for (int i = 0x1000; i < end - pat.Length; i++)
            {
                int j = 0;
                while (j < pat.Length && (pat[j] < 0 || img[i + j] == pat[j])) j++;
                if (j == pat.Length) list.Add(ImageBase + (uint)i);
            }
        }
        // the stub reads the client from the first site, so all five have to use the same one
        if (list.Select(va => BitConverter.ToUInt32(img, (int)(va - ImageBase) + 2)).Distinct().Count() > 1) return new List<uint>();
        return list.Count == 5 ? list : new List<uint>();
    }

    // 13 bytes: mov ecx,[client] / mov r,[ecx] / mov r,[r+74h] / call r
    static void PatchFadeFrameReads(byte[] img, List<uint> sites, uint fpsVa, uint stubVa)
    {
        Func<uint, byte[]> u = BitConverter.GetBytes;
        WriteArtClock(stubVa, fpsVa, true);
        foreach (uint site in sites)
        {
            var p = new List<byte> { 0xE8 }; p.AddRange(u(stubVa - (site + 5))); p.AddRange(Enumerable.Repeat((byte)0x90, 8));
            Write(site, p.ToArray());
        }
    }

    // scrolling moves a fixed step per frame
    const string ScrollByPattern = "A1 ?? ?? ?? ?? 83 EC 60 80 B8 BC 00 00 00 00 56 8B F1 74 06 80 7E 48 00 75 09 80 BE 35 27 00 00 00 74 09 33 C0 5E 83 C4 60 C2 04 00";

    const string ScrollByPatternCnc3 = "55 8B EC A1 ?? ?? ?? ?? 83 EC 64 80 B8 CC 00 00 00 00 53 8B D9 74 0D 80 7B 44 00 74 07 33 C0 E9";

    static uint FindScrollBySlot(byte[] img, out uint func)
    {
        func = FindUnique(img, ScrollByPattern);
        if (func == 0) func = FindUnique(img, ScrollByPatternCnc3);   // tw / kw
        if (func == 0) return 0;
        uint slot = 0;
        for (int o = TextEnd(img) & ~3; o + 4 <= img.Length; o += 4)
            if (BitConverter.ToUInt32(img, o) == func) { if (slot != 0) return 0; slot = ImageBase + (uint)o; }
        return slot;
    }

    static void PatchScrollBy(uint slot, uint func, int fps, uint scaleVa, uint tmpVa, uint stubVa)
    {
        Func<uint, byte[]> u = BitConverter.GetBytes;
        Write(scaleVa, BitConverter.GetBytes(30f / fps));
        var s = new List<byte> { 0x8B, 0x44, 0x24, 0x04, 0xF3, 0x0F, 0x10, 0x00 };   // mov eax,[esp+4] / movss xmm0,[eax]
        s.AddRange(new byte[] { 0xF3, 0x0F, 0x59, 0x05 }); s.AddRange(u(scaleVa));    // mulss xmm0,[scale]
        s.AddRange(new byte[] { 0xF3, 0x0F, 0x11, 0x05 }); s.AddRange(u(tmpVa));      // movss [tmp],xmm0
        s.AddRange(new byte[] { 0xF3, 0x0F, 0x10, 0x40, 0x04 });                      // movss xmm0,[eax+4]
        s.AddRange(new byte[] { 0xF3, 0x0F, 0x59, 0x05 }); s.AddRange(u(scaleVa));    // mulss xmm0,[scale]
        s.AddRange(new byte[] { 0xF3, 0x0F, 0x11, 0x05 }); s.AddRange(u(tmpVa + 4));  // movss [tmp+4],xmm0
        s.AddRange(new byte[] { 0xC7, 0x44, 0x24, 0x04 }); s.AddRange(u(tmpVa));      // mov [esp+4],tmp
        s.Add(0xE9); s.AddRange(u(func - (stubVa + (uint)s.Count + 4)));              // jmp scrollBy
        Write(stubVa, s.ToArray());
        Write(slot, u(stubVa));
    }

    // Camera distance is independent of the rate-corrected wheel / key steps below.
    // RA3's clamp and session guard are adapted from TheeHorse's SAGE Unlocked.
    // TW/KW inline the clamp, reading the maximum once for comparison and a
    // second time for assignment. Both reads must return the same scaled value.
    internal sealed class ZoomSites
    {
        public uint[] MaxReads;
        public int Length;
        public uint Network, FarPlane, WheelBounds, WheelPosition;
        public bool Cnc3;
    }

    const string ZoomClampRa3 = "8B 96 FC 26 00 00 8B 42 04 57 8D BE FC 26 00 00 8B CF FF D0 8B 17 8B 02 51 8B CF D9 1C 24 FF D0";
    const string ZoomClampCnc3 = "8D BE B8 24 00 00 8B 07 8B CF FF 10 D9 46 40 D9 C9 DF F1 DD D8 76 09 8B 07 8B CF FF 10 D9 5E 40 " +
                                 "8B 07 8B CF FF 50 04 D9 46 40 DF F1 DD D8 76 0A 8B 07 8B CF FF 50 04 D9 5E 40 5F";
    const string SessionChecks = "0F 84 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 0F 85 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 0F 85";

    // The ordinary tactical camera uses a far plane of 1800 world units.
    // Kane's Wrath also has a 4500-unit path for some views. Leave that alone.
    const string FarPlaneRa3 = "F3 0F 10 46 34 F3 0F 59 05 ?? ?? ?? ?? 83 EC 08 8D BE 1C 01 00 00 F3 0F 11 44 24 04 D9 1C 24";
    const string FarPlaneTw = "F3 0F 10 80 70 09 00 00 F3 0F 59 05 ?? ?? ?? ?? 51 51 8B 8B 08 01 00 00 F3 0F 11 44 24 04 D9 1C 24 E8";
    const string FarPlaneKw = "D9 05 ?? ?? ?? ?? D9 C9 DF F1 DD D8 76 0A F3 0F 10 05 ?? ?? ?? ?? EB 08 F3 0F 10 05 ?? ?? ?? ?? " +
                              "A1 ?? ?? ?? ?? D9 05 ?? ?? ?? ?? F3 0F 10 88 70 09 00 00 51 51 8B 8B 08 01 00 00 F3 0F 59 C8 F3 0F 11 4C 24 04 D9 1C 24 E8";

    // C&C3 decodes the same WM_MOUSEWHEEL coordinates twice. Its bounds
    // check and ScreenToClient call both need signed virtual desktop pixels.
    // RA3 and Uprising already sign-extend these coordinates.
    const string WheelBoundsCnc3 = "8B 75 14 8D 45 F0 50 FF 35 ?? ?? ?? ?? 0F B7 DE C1 EE 10 FF 15 ?? ?? ?? ?? " +
                                   "3B 5D F0 7C ?? 3B 5D F8 7F ?? 3B 75 F4 7C ?? 3B 75 FC 7F ??";
    const string WheelPositionCnc3 = "0F B7 C7 89 45 F0 8D 45 F0 50 FF 35 ?? ?? ?? ?? C1 EF 10 89 7D F4 FF 15 ?? ?? ?? ?? " +
                                     "8B 45 FC C1 E8 10 0F BF C0 89 46 0C";

    internal static ZoomSites FindZoomSites(byte[] img, Game game)
    {
        bool cnc3 = game.Id == "tw" || game.Id == "kw";
        uint clamp = FindUnique(img, cnc3 ? ZoomClampCnc3 : ZoomClampRa3);
        uint check = FindUnique(img, (cnc3 ? "8B 3D ?? ?? ?? ?? 85 FF " : "8B 35 ?? ?? ?? ?? 3B F5 ") + SessionChecks);
        if (clamp == 0 || check == 0) return null;

        // Confirm the network singleton is loaded again after the player count
        // check. If either reference is absent or ambiguous leave the view alone.
        int offset = (int)(check - ImageBase), reload = offset + (cnc3 ? 0x47 : 0x49);
        uint net = BitConverter.ToUInt32(img, offset + 2);
        if ((net & 3) != 0 || net < ImageBase + TextEnd(img) || net - ImageBase > img.Length - 4 ||
            img[reload] != 0x8B || img[reload + 1] != 0x0D || BitConverter.ToUInt32(img, reload + 2) != net)
            return null;
        bool kw = game.Id == "kw";
        uint depth = FindUnique(img, kw ? FarPlaneKw : cnc3 ? FarPlaneTw : FarPlaneRa3);
        if (depth == 0) return null;
        uint far = depth + (kw ? 24u : cnc3 ? 8u : 5u);
        // The setter calls this same view's camera transform after clamping.
        uint call = clamp + (cnc3 ? 0x61u : 0x5Fu);
        int c = (int)(call - ImageBase);
        if (img[c] != 0xE8 || call + 5 + BitConverter.ToInt32(img, c + 1) != far - (kw ? 0x48 : cnc3 ? 0x26 : 0x53) ||
            FloatAt(img, BitConverter.ToUInt32(img, (int)(far - ImageBase + 4))) != 1800f) return null;
        uint bounds = 0, position = 0;
        if (cnc3)
        {
            bounds = FindUnique(img, WheelBoundsCnc3);
            position = FindUnique(img, WheelPositionCnc3);
            if (bounds == 0 || position == 0 ||
                BitConverter.ToUInt32(img, (int)(bounds - ImageBase + 9)) !=
                BitConverter.ToUInt32(img, (int)(position - ImageBase + 12))) return null;
        }
        return new ZoomSites {
            MaxReads = cnc3 ? new[] { clamp + 32, clamp + 48 } : new[] { clamp + 10 },
            Length = cnc3 ? 7 : 10,
            Network = net, FarPlane = far, Cnc3 = cnc3,
            WheelBounds = bounds, WheelPosition = position
        };
    }

    static void PatchZoomLimit(byte[] img, ZoomSites zoom, uint factor, uint stub)
    {
        // Replay the original argument-free virtual getter. Its result is in
        // ST(0). The session check runs on every input, including after leaving
        // a skirmish for a network match in the same process.
        uint normalMax = stub + 0xA0;
        Write(normalMax, new byte[4]);
        var s = new Asm(stub);
        s.E(img.Skip((int)(zoom.MaxReads[0] - ImageBase)).Take(zoom.Length).ToArray());
        s.E(0xC7, 0x05); s.D(normalMax); s.D(0);             // no extension by default
        s.E(0x83, 0x3D); s.D(zoom.Network); s.E(0x00);        // cmp [network], 0
        s.J(0x75, "original");
        s.E(0x81, 0x3D); s.D(factor); s.D(0x3F800000);      // original 1.0 setting
        s.J(0x74, "original");
        s.E(0xD9, 0x15); s.D(normalMax);                     // fst [normalMax], keep ST(0)
        s.E(0xD8, 0x0D); s.D(factor);                        // fmul [maxZoomFactor]
        s.L("original");
        s.E(0xC3);
        Write(stub, s.Done(0x40));
        foreach (uint site in zoom.MaxReads) CallAtZoomSite(site, zoom.Length, stub);

        // Only extend the far plane while above the map's original maximum.
        // Scale with actual distance, including intermediate wheel steps. A
        // smaller near/far ratio at normal zoom would cost depth precision.
        uint depth = stub + 0x40;
        var d = new Asm(depth);
        d.E(img.Skip((int)(zoom.FarPlane - ImageBase)).Take(8).ToArray()); // original XMM0
        d.E(0x50);                                            // save eax
        d.E(0xA1); d.D(normalMax);
        d.E(0x85, 0xC0); d.J(0x7E, "done");                  // no positive limit recorded
        d.E(0x83, 0x3D); d.D(zoom.Network); d.E(0); d.J(0x75, "done");
        // Height and zoom-limited flag live at [ebx+40h/44h] on TW/KW
        // and [esi+44h/48h] on RA3. Skip unlimited scripted cameras.
        byte view = zoom.Cnc3 ? (byte)0x43 : (byte)0x46;
        byte height = zoom.Cnc3 ? (byte)0x40 : (byte)0x44;
        d.E(0x80, (byte)(view | 0x38), (byte)(height + 4), 0); d.J(0x74, "done");
        d.E(0x39, view, height); d.J(0x7E, "done");           // positive float bits sort by height
        d.E(0xF3, 0x0F, 0x5E, 0x05); d.D(normalMax);          // divss xmm0, [normalMax]
        d.E(0xF3, 0x0F, 0x59, view, height);                  // mulss xmm0, [view+height]
        d.L("done");
        d.E(0x58, 0xC3);
        Write(depth, d.Done(0x60));
        CallAtZoomSite(zoom.FarPlane, 8, depth);

        if (zoom.Cnc3)
        {
            Write(zoom.WheelBounds + 14, new byte[] { 0xBF });    // movsx ebx, si
            Write(zoom.WheelBounds + 17, new byte[] { 0xFE });    // sar esi, 16
            Write(zoom.WheelPosition + 1, new byte[] { 0xBF });   // movsx eax, di
            Write(zoom.WheelPosition + 17, new byte[] { 0xFF });  // sar edi, 16
        }
    }

    static void CallAtZoomSite(uint site, int length, uint target)
    {
        var call = new Asm(site);
        call.Rel(0xE8, target);
        while (call.B.Count < length) call.E(0x90);
        Write(site, call.Done(length));
    }

    // held camera keys
    const string HeldZoomPattern = "80 7C 24 08 00 74 10 8B 0D ?? ?? ?? ?? 8B 01 8B 90 ?? ?? 00 00 FF D2 C2 10 00";
    const string ViewZoomInPattern = "56 8B F1 57 8B 3E 8B 87 ?? ?? 00 00 FF D0 D8 0D ?? ?? ?? ?? 8B 97 ?? ?? 00 00 51 D8 25 ?? ?? ?? ?? 8B CE D9 1C 24 FF D2 5F 5E C3";
    const string ViewZoomOutPattern = "56 8B F1 57 8B 3E 8B 87 ?? ?? 00 00 FF D0 D8 0D ?? ?? ?? ?? 8B 97 ?? ?? 00 00 51 D8 05 ?? ?? ?? ?? 8B CE D9 1C 24 FF D2 5F 5E C3";
    const string HeldRotatePattern = "80 7C 24 08 00 74 ?? F3 0F 10 41 04 8B 44 24 10 F3 0F 59 05 ?? ?? ?? ?? F3 0F 58 00 F3 0F 11 00 C2 10 00";

    // tw / kw: same idea
    const string HeldZoomPatternCnc3 = "80 7C 24 08 00 74 0E 8B 0D ?? ?? ?? ?? 8B 01 FF 90 ?? 01 00 00 C2 10 00";
    const string ViewZoomInPatternCnc3 = "56 57 8B F9 8B 37 FF 96 ?? ?? 00 00 D8 0D ?? ?? ?? ?? 51 8B CF D8 25 ?? ?? ?? ?? D9 1C 24 FF 96 ?? ?? 00 00 5F 5E C3";
    const string ViewZoomOutPatternCnc3 = "56 57 8B F9 8B 37 FF 96 ?? ?? 00 00 D8 0D ?? ?? ?? ?? 51 8B CF D8 05 ?? ?? ?? ?? D9 1C 24 FF 96 ?? ?? 00 00 5F 5E C3";
    const string HeldRotatePatternCnc3 = "80 7C 24 08 00 74 1E A1 ?? ?? ?? ?? F3 0F 10 80 ?? ?? 00 00 8B 44 24 10 F3 0F 59 41 04 F3 0F 58 00 F3 0F 11 00 C2 10 00";

    // Cnc3: tw/kw layout
    class HeldCamera { public uint ZoomIn, ZoomOut, ViewIn, ViewOut, Rotate; public bool Cnc3; public int Len = 43, MOff = 16, COff = 29; }

    static List<uint> FindAll(byte[] img, string pattern)
    {
        int[] pat = pattern.Split(' ').Select(t => t == "??" ? -1 : Convert.ToInt32(t, 16)).ToArray();
        int end = TextEnd(img);
        var list = new List<uint>();
        for (int i = 0x1000; i < end - pat.Length; i++)
        {
            int j = 0;
            while (j < pat.Length && (pat[j] < 0 || img[i + j] == pat[j])) j++;
            if (j == pat.Length) list.Add(ImageBase + (uint)i);
        }
        return list;
    }

    static float FloatAt(byte[] img, uint va)
    {
        int o = (int)(va - ImageBase);
        return o > 0 && o + 4 <= img.Length ? BitConverter.ToSingle(img, o) : float.NaN;
    }

    static HeldCamera FindHeldCamera(byte[] img)
    {
        Func<uint, int, uint> dw = (va, off) => BitConverter.ToUInt32(img, (int)(va - ImageBase) + off);
        bool cnc3 = false;
        var pair = FindAll(img, HeldZoomPattern);
        if (pair.Count == 0) { pair = FindAll(img, HeldZoomPatternCnc3); cnc3 = true; }
        int gap = cnc3 ? 0x18 : 0x20;
        if (pair.Count != 2 || pair[1] != pair[0] + gap || dw(pair[0], 9) != dw(pair[1], 9) || dw(pair[1], 17) != dw(pair[0], 17) + 4)
            return null;   // zoom in, then zoom out right after: same view, next slot
        var h = cnc3
            ? new HeldCamera { ZoomIn = pair[0], ZoomOut = pair[1], ViewIn = FindUnique(img, ViewZoomInPatternCnc3), ViewOut = FindUnique(img, ViewZoomOutPatternCnc3),
                               Rotate = FindUnique(img, HeldRotatePatternCnc3), Cnc3 = true, Len = 39, MOff = 14, COff = 23 }
            : new HeldCamera { ZoomIn = pair[0], ZoomOut = pair[1], ViewIn = FindUnique(img, ViewZoomInPattern), ViewOut = FindUnique(img, ViewZoomOutPattern), Rotate = FindUnique(img, HeldRotatePattern) };
        if (h.ViewIn == 0 || h.ViewOut == 0 || h.Rotate == 0) return null;
        // the stock steps, so we know we have the right functions
        if (Math.Abs(FloatAt(img, dw(h.ViewIn, h.MOff)) - 0.96f) > 1e-4 || Math.Abs(FloatAt(img, dw(h.ViewOut, h.MOff)) - 1.05f) > 1e-4) return null;
        if (FloatAt(img, dw(h.ViewIn, h.COff)) != 1f || FloatAt(img, dw(h.ViewOut, h.COff)) != 1f) return null;
        // the view's function table has zoomIn / zoomOut next to each other
        bool table = false;
        for (int o = TextEnd(img); o + 8 <= img.Length && !table; o += 4)
            table = BitConverter.ToUInt32(img, o) == h.ViewIn && BitConverter.ToUInt32(img, o + 4) == h.ViewOut;
        return table ? h : null;
    }

    // tw / kw effects that count drawn frames
    const string CameraStepPattern = "80 BB C8 00 00 00 00 75 6F D9 05 ?? ?? ?? ?? 51";
    const string LaserStepPattern = "0F 2F F1 F3 0F 10 1D ?? ?? ?? ?? F3 0F 2A E0 0F 28 EC F3 0F 59 EB";
    // absolute frame reads (getFrame = slot 78h here) where the art is made in 30fps frames
    const string TracerResetPattern = "8B 01 FF 50 78 89 86 90 00 00 00 5E C3";
    const string TracerUpdatePattern = "8B 01 57 FF 50 78 3B 86 90 00 00 00";
    const string CloudPattern = "8B 01 FF 50 78 33 DB 32 C9 39 46 70";
    const string Anim2DSetPattern = "66 89 46 04 8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 89 46 08";
    const string Anim2DUpdatePattern = "8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 2B 46 08 3B 46 18";
    // cpu particles step once per call
    const string ParticlePatternCnc3 = "8B F1 E8 ?? ?? ?? ?? 83 66 40 00 6A 02 8D BE 8C 00 00 00 5B FF 77 04 8B CF";
    // ability placement circles
    const string ThrobPattern = "8B 0D ?? ?? ?? ?? 8B 01 57 FF 50 78 8B F8 8B 06 D9 40 14 51 D8 0D ?? ?? ?? ?? 51 DD 1C 24";
    // camera shake: amplitude *= 0.75 every frame
    const string ShakePattern = "A1 ?? ?? ?? ?? 80 B8 44 0F 00 00 00 74 09 80 B8 45 0F 00 00 00 74 22 F3 0F 59 05 ?? ?? ?? ?? F3 0F 11 43 78";

    // drawable fades
    const string Cnc3FadeSetPattern = "89 86 20 02 00 00 8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 89 86 54 04 00 00";
    const string Cnc3FadeSet2Pattern = "89 86 24 02 00 00 8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 89 86 54 04 00 00";
    const string Cnc3FadeUpdatePattern = "8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 8B D0 8D 8E 54 04 00 00 2B 11 89 01";
    // a second drawable timer
    const string Cnc3PulseSetPattern = "8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 89 86 58 04 00 00 5E C2 08 00";
    const string Cnc3PulseUpdatePattern = "8B 0D ?? ?? ?? ?? 8B 01 53 FF 50 78 8B C8 2B 8E 58 04 00 00 33 D2 42 3B CA";

    class Cnc3Fx { public uint CameraStep, LaserStep, Throb, Shake, PfxSite, PfxSim; public List<uint> Frame5 = new List<uint>(); public uint TracerUpdate;
                   public List<uint> Fades = new List<uint>(); public uint PulseSet, PulseUpdate; }

    static Cnc3Fx FindCnc3Fx(byte[] img, uint modelStep)
    {
        Func<uint, int, uint> dw = (va, off) => BitConverter.ToUInt32(img, (int)(va - ImageBase) + off);
        var fx = new Cnc3Fx();
        uint cam = FindUnique(img, CameraStepPattern), laser = FindUnique(img, LaserStepPattern);
        // only if they read the same 1/30 the model step reads
        if (cam != 0 && laser != 0 && modelStep != 0 && dw(cam, 11) == dw(modelStep, 0) && dw(laser, 7) == dw(modelStep, 0))
        { fx.CameraStep = cam + 11; fx.LaserStep = laser + 7; }
        uint tr = FindUnique(img, TracerResetPattern), tu = FindUnique(img, TracerUpdatePattern), cl = FindUnique(img, CloudPattern);
        uint aset = FindUnique(img, Anim2DSetPattern), aupd = FindUnique(img, Anim2DUpdatePattern);
        if (tr != 0 && tu != 0) { fx.Frame5.Add(tr); fx.TracerUpdate = tu; }
        if (cl != 0) fx.Frame5.Add(cl);
        if (aset != 0 && aupd != 0) { fx.Frame5.Add(aset + 10); fx.Frame5.Add(aupd + 6); }   // both or neither (they get subtracted)
        uint p = FindUnique(img, ParticlePatternCnc3);
        if (p != 0) { fx.PfxSite = p + 2; fx.PfxSim = p + 7 + dw(p, 3); }
        uint th = FindUnique(img, ThrobPattern);
        // framesPerMs: a global set to 0.03 at startup
        if (th != 0 && dw(th, 22) >= ImageBase + (uint)TextEnd(img)) fx.Throb = th + 22;
        // fades: all four or none (mixing clocks breaks the subtraction)
        var fs = FindAll(img, Cnc3FadeSetPattern);
        uint fs2 = FindUnique(img, Cnc3FadeSet2Pattern), fu = FindUnique(img, Cnc3FadeUpdatePattern);
        if (fs.Count == 2 && fs2 != 0 && fu != 0) fx.Fades.AddRange(new[] { fs[0] + 12, fs[1] + 12, fs2 + 12, fu + 6 });
        uint ps = FindUnique(img, Cnc3PulseSetPattern), pu = FindUnique(img, Cnc3PulseUpdatePattern);
        if (ps != 0 && pu != 0) { fx.PulseSet = ps + 6; fx.PulseUpdate = pu + 6; }
        uint sh = FindUnique(img, ShakePattern);
        if (sh != 0 && FloatAt(img, dw(sh, 27)) == 0.75f) fx.Shake = sh + 27;
        return fx;
    }

    // tw/kw tracers
    const string TracerGatePattern = "8B 01 57 FF 50 78 3B 86 90 00 00 00 0F 84";
    const string TracerSpawnPattern = "D9 5D 0C F3 0F 10 45 0C F3 0F 58 46 7C F3 0F 11 45 0C D9 45 0C";
    const string TracerBulletPattern = "3B 46 6C 0F 83 ?? ?? ?? ?? F3 0F 10 56 18 F3 0F 10 5E 58 F3 0F 10 46 20";
    class TracerSites { public uint Gate, Skip, Spawn, Step, Spacing, Bullet; }

    static TracerSites FindTracers(byte[] img)
    {
        uint g = FindUnique(img, TracerGatePattern), s = FindUnique(img, TracerSpawnPattern), b = FindUnique(img, TracerBulletPattern);
        if (g == 0 || s == 0 || b == 0) return null;
        Func<uint, string, bool> at = (va, hex) => hex.Split(' ').Select((t, i) => Convert.ToByte(t, 16) == img[(int)(va - ImageBase) + i]).All(x => x);
        // step and spacing sit at fixed distances from the spawn add in all four builds
        if (!at(s + 0x46, "F3 0F 10 41 1C 8D 86 88 00 00 00 F3 0F 58 00") || !at(s + 0x84, "85 DB F3 0F 5E 45 FC F3 0F 11 4E 34")) return null;
        return new TracerSites { Gate = g, Skip = g + 18 + BitConverter.ToUInt32(img, (int)(g - ImageBase) + 14),
                                 Spawn = s + 3, Step = s + 0x46, Spacing = s + 0x86, Bullet = b + 14 };
    }

    // mem: k = 30/fps
    static void PatchTracers(TracerSites t, int fps, uint fpsVa, uint mem)
    {
        uint k = mem, last = mem + 4, gate = mem + 0x10, spawn = mem + 0x40, step = mem + 0x60, spacing = mem + 0x70, bullet = mem + 0x80;
        Write(k, BitConverter.GetBytes(30f / fps));
        Write(last, BitConverter.GetBytes(0u));
        // Return the art frame, with ZF set for duplicate draws.
        var g = new Asm(gate);
        g.E(0x8B, 0x01, 0xFF, 0x50, 0x78, 0x3B, 0x05); g.D(last); g.J(0x74, "same");   // mov eax,[ecx] / call [eax+78h] / cmp eax,[last] / je
        g.E(0xA3); g.D(last);                                                           // mov [last],eax
        g.E(0xA1); g.D(fpsVa + FrameRuntime.ArtCeil);
        g.E(0x85, 0xE4);                                                                // test esp,esp (ZF=0)
        g.L("same"); g.E(0xC3);
        Write(gate, g.Done(0x30));
        Func<uint, byte[], byte[]> scaled = (va, load) =>
        {
            var a = new Asm(va); a.E(load); a.E(0xF3, 0x0F, 0x59, 0x05); a.D(k); a.E(0xC3); return a.Done(0x10);   // <load> / mulss xmm,[k] / ret
        };
        var sp = new Asm(spawn);
        sp.E(0xF3, 0x0F, 0x10, 0x45, 0x0C, 0xF3, 0x0F, 0x59, 0x05); sp.D(k);   // movss xmm0,[ebp+0Ch] / mulss xmm0,[k]
        sp.E(0xF3, 0x0F, 0x58, 0x46, 0x7C, 0xC3);                              // addss xmm0,[esi+7Ch] / ret
        Write(spawn, sp.Done(0x20));
        Write(step, scaled(step, new byte[] { 0xF3, 0x0F, 0x10, 0x41, 0x1C }));
        Write(spacing, scaled(spacing, new byte[] { 0xF3, 0x0F, 0x5E, 0x45, 0xFC }));
        Write(bullet, scaled(bullet, new byte[] { 0xF3, 0x0F, 0x10, 0x5E, 0x58 }));
        Func<uint, uint, byte[]> call = (site, to) => new byte[] { 0xE8 }.Concat(BitConverter.GetBytes(to - (site + 5))).ToArray();
        // gate: push edi / call stub / jz skip / nop x6 (18 bytes)
        Write(t.Gate, new byte[] { 0x57 }.Concat(call(t.Gate + 1, gate)).Concat(new byte[] { 0x0F, 0x84 })
                                .Concat(BitConverter.GetBytes(t.Skip - (t.Gate + 12))).Concat(Enumerable.Repeat((byte)0x90, 6)).ToArray());
        Write(t.Spawn, call(t.Spawn, spawn).Concat(Enumerable.Repeat((byte)0x90, 5)).ToArray());
        Write(t.Step, call(t.Step, step));
        Write(t.Spacing, call(t.Spacing, spacing));
        Write(t.Bullet, call(t.Bullet, bullet));
    }

    // tw/kw tint envelope update (selection flash, #31): steps per call, runs every drawn frame
    const string EnvUpdatePattern = "55 8B EC 83 EC 0C 53 56 8B F1 0F BE 46 38 83 E8 00 57";

    static void PatchEnvGate(uint fn, uint client, uint fpsVa, uint stubVa)
    {
        // run only on drawn frames that start a new 30 hz frame
        var g = new Asm(stubVa);
        WhenArtAdvances(g, fpsVa, "run");
        g.E(0xC3);
        g.L("run");
        g.E(0x55, 0x8B, 0xEC, 0x83, 0xEC, 0x0C);   // push ebp / mov ebp,esp / sub esp,0Ch
        g.Rel(0xE9, fn + 6);
        Write(stubVa, g.Done(0x40));
        Write(fn, new byte[] { 0xE9 }.Concat(BitConverter.GetBytes(stubVa - (fn + 5))).Concat(new byte[] { 0x90 }).ToArray());
    }

    // stepVa holds 1/fps already. stubVa: 30hz frame stub (slot 78h), dataVa: 2 floats
    static void PatchCnc3Fx(Cnc3Fx fx, int fps, uint fpsVa, uint stepVa, uint stubVa, uint dataVa)
    {
        Func<uint, byte[]> u = BitConverter.GetBytes;
        if (fx.CameraStep != 0) Redirect(new List<uint> { fx.CameraStep, fx.LaserStep }, stepVa);
        bool fades = fx.Fades.Count > 0, pulse = fx.PulseSet != 0;
        if ((fx.Frame5.Count > 0 || fx.TracerUpdate != 0) || fades || pulse)
        {
            WriteArtClock(stubVa, fpsVa, true);
            // mov eax,[ecx] / call [eax+78h] (5 bytes) -> call stub
            var five = new List<uint>();
            five.AddRange(fx.Frame5);
            if (fades) five.AddRange(fx.Fades);
            if (pulse) five.Add(fx.PulseSet);
            foreach (uint site in five)
            {
                var p = new List<byte> { 0xE8 }; p.AddRange(u(stubVa - (site + 5)));
                Write(site, p.ToArray());
            }
            // mov eax,[ecx] / push edi / call [eax+78h] (6 bytes) -> push edi / call stub
            if (fx.TracerUpdate != 0)
            {
                var p = new List<byte> { 0x57, 0xE8 }; p.AddRange(u(stubVa - (fx.TracerUpdate + 6)));
                Write(fx.TracerUpdate, p.ToArray());
            }
            // mov eax,[ecx] / push ebx / call [eax+78h] -> push ebx / call stub
            if (pulse)
            {
                var p = new List<byte> { 0x53, 0xE8 }; p.AddRange(u(stubVa - (fx.PulseUpdate + 6)));
                Write(fx.PulseUpdate, p.ToArray());
                Write(fx.PulseUpdate + 16, new byte[] { 0x90 });
            }
        }
        if (fx.Throb != 0)
        {
            Write(dataVa, BitConverter.GetBytes(fps / 1000f));   // frames per ms at this fps
            Redirect(new List<uint> { fx.Throb }, dataVa);
        }
        if (fx.Shake != 0)
        {
            Write(dataVa + 4, BitConverter.GetBytes((float)Math.Pow(0.75, 30.0 / fps)));   // same decay per second
            Redirect(new List<uint> { fx.Shake }, dataVa + 4);
        }
    }

    static void PatchHeldCamera(byte[] img, HeldCamera h, int fps, uint dataVa, uint stubVa)
    {
        double k = 30.0 / fps;
        var zooms = new[] { new { Beh = h.ZoomIn, Fn = h.ViewIn }, new { Beh = h.ZoomOut, Fn = h.ViewOut } };
        for (int i = 0; i < 2; i++)
        {
            // z = m*z +/- c per frame
            byte[] code = img.Skip((int)(zooms[i].Fn - ImageBase)).Take(h.Len).ToArray();
            double m = FloatAt(img, BitConverter.ToUInt32(code, h.MOff)), c = FloatAt(img, BitConverter.ToUInt32(code, h.COff));
            timing.SetZoom(i, m, c);
            double m2 = Math.Pow(m, k), c2 = c * (1 - m2) / (1 - m);
            uint mVa = dataVa + (uint)(i * 8), cVa = mVa + 4, stub = stubVa + (uint)(i * 0x40);
            Write(mVa, BitConverter.GetBytes((float)m2));
            Write(cVa, BitConverter.GetBytes((float)c2));
            BitConverter.GetBytes(mVa).CopyTo(code, h.MOff);   // fmul [m']
            BitConverter.GetBytes(cVa).CopyTo(code, h.COff);   // fsub/fadd [c']
            Write(stub, code);
            // behavior: mov ecx,[view]
            uint site = zooms[i].Beh + 13;
            var p = new List<byte> { 0xE8 }; p.AddRange(BitConverter.GetBytes(stub - (site + 5))); p.AddRange(Enumerable.Repeat((byte)0x90, h.Cnc3 ? 3 : 5));
            Write(site, p.ToArray());
        }
        if (h.Cnc3)
        {
            // movss xmm0,[gd+off] / mov eax,[esp+10h] / mulss xmm0,[ecx+4]
            uint site = h.Rotate + 12, rstub = stubVa + 0x80;
            Write(dataVa + 0x10, BitConverter.GetBytes((float)k));
            var s = new List<byte>(img.Skip((int)(site - ImageBase)).Take(8));                     // movss xmm0,[eax+off]
            s.AddRange(new byte[] { 0xF3, 0x0F, 0x59, 0x41, 0x04, 0xF3, 0x0F, 0x59, 0x05 });         // mulss xmm0,[ecx+4] / mulss xmm0,[k]
            s.AddRange(BitConverter.GetBytes(dataVa + 0x10));
            s.AddRange(new byte[] { 0x8B, 0x44, 0x24, 0x14, 0xC3 });                                // mov eax,[esp+14h] (the call pushed 4) / ret
            Write(rstub, s.ToArray());
            var p = new List<byte> { 0xE8 }; p.AddRange(BitConverter.GetBytes(rstub - (site + 5))); p.AddRange(Enumerable.Repeat((byte)0x90, 12));
            Write(site, p.ToArray());
            return;
        }
        uint rotOperand = h.Rotate + 0x14;
        float rot = FloatAt(img, BitConverter.ToUInt32(img, (int)(rotOperand - ImageBase)));
        timing.Rotation = rot;
        Write(dataVa + 0x10, BitConverter.GetBytes((float)(rot * k)));
        Redirect(new List<uint> { rotOperand }, dataVa + 0x10);
    }

    // units only interpolate for 6 frames after a logic update
    static readonly string[] InterpWindowPatterns = {
        "2B 86 30 01 00 00 83 F8 06",                                            // ra3
        "FF 50 78 2B 83 38 01 00 00 83 F8 06", "FF 50 78 2B 86 38 01 00 00 83 F8 06",   // tw
        "FF 50 78 2B 07 83 F8 06", "FF 50 78 2B 06 83 F8 06" };                   // kw

    static List<uint> FindInterpWindow(byte[] img)
    {
        var list = new List<uint>();
        int end = TextEnd(img);
        foreach (string pattern in InterpWindowPatterns)
        {
            int[] pat = pattern.Split(' ').Select(x => Convert.ToInt32(x, 16)).ToArray();
            for (int i = 0x1000; i < end - pat.Length; i++)
            {
                int j = 0;
                while (j < pat.Length && img[i + j] == pat[j]) j++;
                if (j == pat.Length) list.Add(ImageBase + (uint)(i + pat.Length - 1));
            }
        }
        // ra3 has 2, uprising 3
        return list.Count == 2 || list.Count == 3 ? list : new List<uint>();
    }

    static void PatchInterpWindow(List<uint> sites)
    {
        // This signed-byte age cutoff counts draws. Reserve all 127 so
        // switching to Unlimited doesn't freeze movement between logic ticks.
        const byte frames = 127;
        foreach (uint s in sites)
        {
            Write(s, new[] { frames });
        }
    }

    // mini assembler for stubs
    class Asm
    {
        public readonly List<byte> B = new List<byte>();
        readonly uint org;
        readonly Dictionary<string, int> labels = new Dictionary<string, int>();
        readonly List<Tuple<int, string>> fixes = new List<Tuple<int, string>>();
        public Asm(uint org) { this.org = org; }
        public void E(params byte[] b) { B.AddRange(b); }
        public void D(uint v) { B.AddRange(BitConverter.GetBytes(v)); }
        public void L(string name) { labels[name] = B.Count; }
        // pass the short opcode, always emits rel32
        public void J(byte op, string name)
        {
            if (op == 0xEB) B.Add(0xE9); else { B.Add(0x0F); B.Add((byte)(0x80 + (op - 0x70))); }
            fixes.Add(Tuple.Create(B.Count, name)); D(0);
        }
        public void Rel(byte op, uint target) { B.Add(op); D(target - (org + (uint)B.Count + 4)); }
        public byte[] Done(int max)
        {
            foreach (var f in fixes)
            {
                int rel = labels[f.Item2] - (f.Item1 + 4);
                byte[] r = BitConverter.GetBytes(rel);
                for (int i = 0; i < 4; i++) B[f.Item1 + i] = r[i];
            }
            if (B.Count > max) throw new Exception("stub too big");
            return B.ToArray();
        }
    }

    // each 15hz tick is 6 phases
    class SchedSite { public uint Advance, Exit, TimeFn; public byte Phase, Interp; public uint Dispatch; public int Tick = 200; public uint FfGlobal, FfOff; }   // Tick: logic tick in 1/3 ms (200 = 15 hz, 600 = 5 hz)

    const string SchedPatternA = "8B 0D ?? ?? ?? ?? BB 01 00 00 00 88 99 C4 00 00 00 8B 4E 58 83 F9 06 75 1A 80 7E 64 00 74 14 A1 ?? ?? ?? ?? 33 D2 F7 35";
    const string SchedPatternB = "8B 16 50 8B 82 90 00 00 00 8B CE FF D0 8B 0D ?? ?? ?? ?? 8B 11 8B 82 A0 00 00 00 5F 5E 5B 83 C4 04";
    const string SchedPatternCnc3A = "33 DB 43 88 98 D4 00 00 00 8B 4E 40 83 F9 06 75 1A 80 7E 4C 00 74 14 A1";
    const string SchedPatternCnc3B = "8B 16 50 FF 92 94 00 00 00 8B 0D ?? ?? ?? ?? 8B 01 FF 90";

    static bool IsCallTarget(byte[] img, uint va)
    {
        int end = TextEnd(img);
        for (int i = 0x1000; i < end - 5; i++)
            if (img[i] == 0xE8 && CallTarget(img, ImageBase + (uint)i) == va) return true;
        return false;
    }

    static uint CallTarget(byte[] img, uint va)
    {
        if (va == 0 || img[va - ImageBase] != 0xE8) return 0;
        return va + 5 + BitConverter.ToUInt32(img, (int)(va + 1 - ImageBase));
    }

    // fps/logic then cmp 6 (phase dispatcher + tick boundary)
    static bool IsPhaseRatioSite(byte[] img, uint site)
    {
        int o = (int)(site - ImageBase) + 4;
        if (o + 20 > img.Length || img[o] != 0x33 || img[o + 1] != 0xD2 || img[o + 2] != 0xF7 || img[o + 3] != 0x35) return false;
        for (int i = o + 8; i < o + 16; i++)
            if ((img[i] == 0x83 && (img[i + 1] & 0xF8) == 0xF8 && img[i + 2] == 0x06) || (img[i] == 0x6A && img[i + 1] == 0x06)) return true;
        return false;
    }

    static SchedSite FindScheduler(byte[] img)
    {
        uint a = FindUnique(img, SchedPatternA), b = FindUnique(img, SchedPatternB), lim = FindUnique(img, LimiterPatternRA3);
        if (a != 0 && b != 0 && b - a == 0x124 && lim != 0)   // ra3
        {
            var s = new SchedSite { Advance = a + 0x11, Exit = b + 0xD, Phase = 0x58, Interp = 0x60, Dispatch = 0x90, TimeFn = CallTarget(img, lim - 0x27) };
            return s.TimeFn != 0 ? s : null;
        }
        a = FindUnique(img, SchedPatternCnc3A); b = FindUnique(img, SchedPatternCnc3B); lim = FindUnique(img, LimiterPatternCnc3);
        if (a != 0 && b != 0 && (b + 9) - (a + 9) == 0xCF && lim != 0)   // tw / kw
        {
            var s = new SchedSite { Advance = a + 9, Exit = b + 9, Phase = 0x40, Interp = 0x48, Dispatch = 0x94, TimeFn = CallTarget(img, lim + 20) };
            return s.TimeFn != 0 ? s : null;
        }
        return null;
    }

    // replay fast forward
    static void FindFastForward(byte[] img, SchedSite s)
    {
        var hits = new List<Tuple<uint, uint>>();
        Action<uint, int, uint, int> add = (m, flagAt, off, gAt) =>
        {
            int o = (int)(m - ImageBase);
            byte[] flag = BitConverter.GetBytes(BitConverter.ToUInt32(img, o + flagAt));
            if (FindAll(img, "80 3D " + string.Join(" ", flag.Select(x => x.ToString("X2"))) + " 00").Count > 0)
                hits.Add(Tuple.Create(BitConverter.ToUInt32(img, o + gAt), off));
        };
        foreach (uint m in FindAll(img, "8B 0D ?? ?? ?? ?? 80 79 ?? 00 74 07 C6 05 ?? ?? ?? ?? 00")) add(m, 14, img[m - ImageBase + 8], 2);
        foreach (uint m in FindAll(img, "A1 ?? ?? ?? ?? 80 B8 ?? ?? 00 00 00 74 07 C6 05 ?? ?? ?? ?? 00")) add(m, 16, BitConverter.ToUInt32(img, (int)(m - ImageBase) + 7), 1);
        if (hits.Count != 1) return;
        s.FfGlobal = hits[0].Item1; s.FfOff = hits[0].Item2;
    }

    static void PatchScheduler(byte[] img, SchedSite site, uint fpsVa, uint mem, bool batches)
    {
        Func<uint, byte[]> u = BitConverter.GetBytes;
        uint eng = mem + 0x3C, now3 = mem + 0x80, t0 = mem + 0x84, pend = mem + 0x88, k200 = mem + 0x8C;
        uint stubA = mem + 0x800, stubB = mem + 0xA00, table = mem + 0xB0, tickFrame = mem + 0xC8, prevNow = mem + 0xCC, prevA = mem + 0xD0;
        // phase k is due once
        int T = site.Tick * 99 / 100;
        for (int k = 1; k <= 6; k++) Write(table + (uint)((k - 1) * 4), BitConverter.GetBytes(k * T / 6 - 3));   // 30 63 97 130 163 197 at 15 hz
        // batches: phases 1-3 run together when the tick starts
        uint itable = table;
        if (batches)
        {
            itable = mem + 0x1000;
            int[] due = { 0, 0, 0, T / 2 - 3, int.MaxValue, int.MaxValue }, band = { 0, 0, 0, T / 2, T / 2, T / 2 };
            for (int k = 0; k < 6; k++) { Write(table + (uint)(k * 4), BitConverter.GetBytes(due[k])); Write(itable + (uint)(k * 4), BitConverter.GetBytes(band[k])); }
        }
        uint exitGlobal = BitConverter.ToUInt32(img, (int)(site.Exit + 2 - ImageBase));
        byte ph = site.Phase;
        Write(k200, BitConverter.GetBytes((float)T));
        // stock sets interp to exactly phase/6
        uint phaseInterp = mem + 0x1020;
        for (int k = 1; k <= 6; k++) Write(phaseInterp + (uint)((k - 1) * 4), BitConverter.GetBytes(Math.Min(1f, (float)(k * (double)(1f / 6f)))));

        // stub A: replaces mov ecx,[esi+phase] / cmp ecx,6
        var a = new Asm(stubA);
        a.E(0x89, 0x35); a.D(eng);                                   // mov [engine],esi
        if (newTickFlag != 0) { a.E(0xC6, 0x05); a.D(newTickFlag); a.E(0x00); }   // mov byte [newtick],0: a new engine update
        a.E(0x50, 0x52, 0x51);                                       // push eax / push edx / push ecx
        a.Rel(0xE8, timing.FrameCallback); a.E(0xA3); a.D(now3);   // current time in thirds of a millisecond
        // replay fast forward
        if (site.FfGlobal != 0) { a.E(0xA1); a.D(site.FfGlobal); a.E(0x85, 0xC0); a.J(0x74, "noff"); a.E(0x80, 0xB8); a.D(site.FfOff); a.E(0x00); a.J(0x75, "pass"); a.L("noff"); }
        a.E(0xA1); a.D(now3);
        a.E(0x83, 0x3D); a.D(t0); a.E(0x00); a.J(0x75, "have");     // first run
        a.E(0xA3); a.D(t0);
        a.L("have");
        a.E(0x8B, 0x4E, ph);                                         // ecx = phase
        a.E(0x83, 0x3D); a.D(pend); a.E(0x00); a.J(0x74, "nopend");  // started a tick last frame?
        a.E(0xC7, 0x05); a.D(pend); a.D(0);
        a.E(0x83, 0xF9, 0x06); a.J(0x72, "nopend");                 // wrapped = it started
        a.E(0x81, 0x2D); a.D(t0); a.D((uint)T);                      // network held it back, undo
        a.L("nopend");
        a.E(0x8B, 0xD0, 0x2B, 0x15); a.D(t0);                        // edx = t = now3 - tickStart
        a.E(0x50, 0x2B, 0x05); a.D(prevA);                           // push eax / eax = frame length
        a.E(0xFF, 0x35); a.D(now3); a.E(0x8F, 0x05); a.D(prevA);    // prevA = now3
        a.E(0x85, 0xC0); a.J(0x7D, "lpos"); a.E(0x33, 0xC0);
        a.L("lpos");
        a.E(0x83, 0xF8, 0x64); a.J(0x7E, "lok"); a.E(0xB8); a.D(100);   // clamp 0..100
        a.L("lok");
        a.E(0x03, 0xD0, 0x58);                                       // edx = t + frame length / pop eax
        a.E(0x83, 0xF9, 0x06); a.J(0x72, "mid");
        // phase 6 done
        a.E(0x81, 0xFA); a.D((uint)(batches ? T - 3 : T + T / 6 - 3)); a.J(0x7C, "idle");
        a.E(0x81, 0x05); a.D(t0); a.D((uint)T);                      // tickStart += one tick
        a.E(0xA3); a.D(tickFrame);
        a.E(0xC7, 0x05); a.D(pend); a.D(1);
        a.E(0x8B, 0xD0, 0x2B, 0x15); a.D(t0);                        // >2 ticks behind, resync
        a.E(0x81, 0xFA); a.D((uint)(2 * T)); a.J(0x7E, "pass");
        a.E(0xA3); a.D(t0); a.J(0xEB, "pass");
        a.L("mid");
        // count timetable entries <= t. phases 3-6 are the object buckets so spread them out
        a.E(0x33, 0xC0);
        a.L("scan");
        a.E(0x3B, 0x14, 0x85); a.D(table); a.J(0x7C, "counted");      // cmp edx,[T + eax*4] / jl
        a.E(0x40, 0x83, 0xF8, 0x06); a.J(0x72, "scan");
        a.L("counted");
        a.E(0x3B, 0xC1); a.J(0x76, "idle");                          // nothing due
        a.L("loop");                                                 // all but the last one
        a.E(0x8D, 0x51, 0x01, 0x3B, 0xD0); a.J(0x73, "pass");
        a.E(0x89, 0x56, ph, 0x50);                                   // [phase]=n / push eax
        a.E(0x8B, 0x04, 0x95); a.D(phaseInterp - 4); a.E(0x89, 0x46, site.Interp);   // [interp] = n/6 like stock (eax popped after)
        a.E(0x52, 0x8B, 0xCE, 0x8B, 0x16, 0xFF, 0x92); a.D(site.Dispatch);   // dispatch(n)
        a.E(0x58, 0x8B, 0x4E, ph); a.J(0xEB, "loop");
        a.L("idle");
        a.E(0x59, 0x5A, 0x58, 0x83, 0xC4, 0x04, 0x57); a.Rel(0xE9, site.Exit);
        a.L("pass");                                                 // back to original
        a.E(0x59, 0x5A, 0x58, 0x8B, 0x4E, ph, 0x83, 0xF9, 0x06, 0xC3);
        Write(stubA, a.Done(0x200));


        // stub B: replaces mov ecx,[global] at the exit
        var b = new Asm(stubB);
        b.E(0x50, 0x52, 0x51);
        if (newTickFlag != 0)
        {
            // a tick started this frame
            b.E(0x83, 0x3D); b.D(pend); b.E(0x01); b.J(0x74, "chk");
            if (site.FfGlobal != 0) { b.E(0xA1); b.D(site.FfGlobal); b.E(0x85, 0xC0); b.J(0x74, "nonew"); b.E(0x80, 0xB8); b.D(site.FfOff); b.E(0x00); b.J(0x74, "nonew"); } else b.J(0xEB, "nonew");
            b.L("chk");
            b.E(0x83, 0x7E, ph, 0x03); b.J(0x75, "nonew");
            b.E(0xC6, 0x05); b.D(newTickFlag); b.E(0x01);
            b.E(0xFF, 0x05); b.D(mem + FrameRuntime.TickCount);
            b.L("nonew");
        }

        {
            b.E(0xA1); b.D(now3); b.E(0x8B, 0xD0, 0x2B, 0x15); b.D(prevNow);   // edx = frame length
            b.E(0xA3); b.D(prevNow);
            b.E(0x85, 0xD2); b.J(0x7D, "dpos"); b.E(0x33, 0xD2);
            b.L("dpos");
            b.E(0x83, 0xFA, 0x64); b.J(0x7E, "dok"); b.E(0xBA); b.D(100);         // clamp 0..100
            b.L("dok");
            b.E(0x2B, 0x05); b.D(t0); b.E(0x03, 0xC2);                           // eax = now - tickStart + frame length
        }
        b.E(0x85, 0xC0); b.J(0x7D, "b1"); b.E(0x33, 0xC0);
        b.L("b1");
        b.E(0x3D); b.D((uint)T); b.J(0x7E, "b2"); b.E(0xB8); b.D((uint)T);
        b.L("b2");
        // keep it between phase/6 and (phase+1)/6, it never runs ahead of what logic did
        b.E(0x8B, 0x56, ph, 0x8D, 0x4A, 0xFF, 0x83, 0xF9, 0x05); b.J(0x77, "b4");     // edx = phase / ecx = phase-1 / ja (not 1..6)
        b.E(0x3B, 0x04, 0x8D); b.D(itable); b.J(0x7D, "b3"); b.E(0x8B, 0x04, 0x8D); b.D(itable);   // eax = max(eax, T[phase-1])
        b.L("b3");
        b.E(0x83, 0xFA, 0x06); b.J(0x7D, "b4");                                    // phase 6: max stays 200
        b.E(0x3B, 0x04, 0x95); b.D(itable); b.J(0x7E, "b4"); b.E(0x8B, 0x04, 0x95); b.D(itable);   // eax = min(eax, T[phase])
        b.L("b4");
        b.E(0x50, 0xDB, 0x04, 0x24, 0xD8, 0x35); b.D(k200); b.E(0xD9, 0x5E, site.Interp, 0x58);   // [interp] = eax / 200
        b.E(0x59, 0x5A, 0x58, 0x8B, 0x0D); b.D(exitGlobal); b.E(0xC3);        Write(stubB, b.Done(0x100));

        var hooks = new List<Tuple<uint, uint>> { Tuple.Create(site.Advance, stubA) };
        hooks.Add(Tuple.Create(site.Exit, stubB));
        foreach (var s in hooks)
        {
            var p = new List<byte> { 0xE8 }; p.AddRange(u(s.Item2 - (s.Item1 + 5))); p.Add(0x90);
            Write(s.Item1, p.ToArray());
        }
    }

    // soviet/empire construction
    const string UnpackPattern =
        "8B 35 ?? ?? ?? ?? 8B 57 ?? D9 86 BC 01 00 00 55 D9 5C 24 14 52 8B CE E8 ?? ?? ?? ?? D8 0D ?? ?? ?? ?? " +
        "D9 7C 24 12 8B CE 0F B7 44 24 12 D8 0D ?? ?? ?? ?? 0D 00 0C 00 00 89 44 24 18 8B 47 ?? D8 4C 24 14 50 " +
        "D9 6C 24 1C DF 7C 24 1C 8B 6C 24 1C D9 6C 24 16 E8 ?? ?? ?? ?? D8 0D ?? ?? ?? ?? 8B 4F ?? D9 7C 24 12 " +
        "0F B7 44 24 12 D8 0D ?? ?? ?? ?? 0D 00 0C 00 00 89 44 24 18 51 D8 4C 24 18 8B CE D9 6C 24 1C DF 7C 24 1C " +
        "8B 5C 24 1C D9 6C 24 16 E8 ?? ?? ?? ?? D8 0D ?? ?? ?? ?? 8B 0D ?? ?? ?? ?? D9 7C 24 12 0F B7 44 24 12 " +
        "D8 0D ?? ?? ?? ?? 0D 00 0C 00 00 89 44 24 18 8B 01 D8 4C 24 14 D9 6C 24 18 DF 7C 24 18 8B 54 24 18 " +
        "89 54 24 14 8B 50 74 D9 6C 24 12 FF D2 8B F0 2B F5 5D 80 7F 45 00 74 22 83 7C 24 24 01 75 0A " +
        "A1 ?? ?? ?? ?? 8B 40 50 EB 0D 8B 0D ?? ?? ?? ?? 8B 11 8B 42 74 FF D0 2B D8";

    static uint FindUnpackProgress(byte[] img)
    {
        int[] pat = UnpackPattern.Split(' ').Select(t => t == "??" ? -1 : Convert.ToInt32(t, 16)).ToArray();
        int end = TextEnd(img), found = -1;
        for (int i = 0x1000; i < end - pat.Length; i++)
        {
            int j = 0;
            while (j < pat.Length && (pat[j] < 0 || img[i + j] == pat[j])) j++;
            if (j < pat.Length) continue;
            if (found >= 0) return 0;
            found = i;
        }
        return found < 0 ? 0 : ImageBase + (uint)found;
    }

    // fine mode (engineVar set by the scheduler): 1/240s units + tick fraction so it's smooth
    static void PatchUnpack(byte[] img, uint block, uint stubVa, uint engineVar, uint fpmFineVa)
    {
        Func<uint, uint> rd = va => BitConverter.ToUInt32(img, (int)(va - ImageBase));
        Func<uint, byte[]> u = BitConverter.GetBytes;
        uint logic = rd(block + 2), conv = block + 0x17 + 5 + rd(block + 0x18), k1000 = rd(block + 0x1E), fpm = rd(block + 0x2F);
        bool fine = engineVar != 0 && img[conv + 0x16 - ImageBase] == 0xD8 && img[conv + 0x17 - ImageBase] == 0x0D
                    && rd(block + 0x6D) == fpm && rd(block + 0xAD) == fpm;
        if (fine)
        {
            uint spf = rd(conv + 0x18);   // seconds per logic frame
            Write(fpmFineVa, BitConverter.GetBytes(0.24f));   // 8x framesPerMs
            var f = new List<byte> { 0x51, 0x8B, 0x0D }; f.AddRange(u(logic));         // push ecx / mov ecx,[TheGameLogic]
            f.AddRange(new byte[] { 0xDB, 0x41, 0x50, 0xA1 }); f.AddRange(u(engineVar)); // fild [ecx+50h] / mov eax,[engine]
            f.AddRange(new byte[] { 0x85, 0xC0, 0x74, 0x03, 0xD8, 0x40, 0x60 });        // fadd [eax+60h] if engine set
            f.AddRange(new byte[] { 0xD8, 0x0D }); f.AddRange(u(spf));                  // fmul [secondsPerFrame]
            f.AddRange(new byte[] { 0xD8, 0x0D }); f.AddRange(u(k1000));                // fmul [1000.0]
            f.AddRange(new byte[] { 0xD8, 0x0D }); f.AddRange(u(fpmFineVa));            // fmul [0.24]
            f.AddRange(new byte[] { 0x83, 0xEC, 0x08, 0xD9, 0x3C, 0x24, 0x0F, 0xB7, 0x04, 0x24, 0x0D, 0x00, 0x0C, 0x00, 0x00,
                                    0x89, 0x44, 0x24, 0x04, 0xD9, 0x6C, 0x24, 0x04, 0xDB, 0x5C, 0x24, 0x04, 0xD9, 0x2C, 0x24,
                                    0x8B, 0x44, 0x24, 0x04, 0x83, 0xC4, 0x08, 0x59, 0xC3 });   // truncate / pop ecx / ret
            Write(stubVa, f.ToArray());
            // start + duration in the same units
            foreach (uint op in new[] { block + 0x2F, block + 0x6D, block + 0xAD })
            {
                Write(op, u(fpmFineVa));
            }
        }
        var s = new List<byte> { 0x51, 0x8B, 0x0D }; s.AddRange(u(logic));   // fallback, whole ticks
        s.AddRange(new byte[] { 0xFF, 0x71, 0x50 });                           // push [ecx+50h]
        s.Add(0xE8); s.AddRange(u(conv - (stubVa + (uint)s.Count + 4)));        // frames -> seconds
        s.AddRange(new byte[] { 0xD8, 0x0D }); s.AddRange(u(k1000));            // fmul [1000.0]
        s.AddRange(new byte[] { 0xD8, 0x0D }); s.AddRange(u(fpm));              // fmul [framesPerMs]
        s.AddRange(new byte[] { 0xD8, 0x89, 0xBC, 0x01, 0x00, 0x00 });          // fmul [ecx+1BCh] game speed
        s.AddRange(new byte[] { 0x83, 0xEC, 0x08, 0xD9, 0x3C, 0x24, 0x0F, 0xB7, 0x04, 0x24, 0x0D, 0x00, 0x0C, 0x00, 0x00,
                                0x89, 0x44, 0x24, 0x04, 0xD9, 0x6C, 0x24, 0x04, 0xDB, 0x5C, 0x24, 0x04, 0xD9, 0x2C, 0x24,
                                0x8B, 0x44, 0x24, 0x04, 0x83, 0xC4, 0x08 });   // truncate
        s.AddRange(new byte[] { 0x59, 0xC3 });                                  // pop ecx / ret
        if (!fine) Write(stubVa, s.ToArray());

        // mov edx,[eax+74h] / fldcw / call edx -> fldcw / call stub
        uint s1 = block + 0xD0;
        var p1 = new List<byte> { 0xD9, 0x6C, 0x24, 0x12, 0xE8 }; p1.AddRange(u(stubVa - (s1 + 9)));
        // mov ecx,[client] / ... / call eax -> call stub
        uint s2 = block + 0xF5;
        var p2 = new List<byte> { 0xE8 }; p2.AddRange(u(stubVa - (s2 + 5))); p2.AddRange(Enumerable.Repeat((byte)0x90, 8));
        foreach (var site in new[] { Tuple.Create(s1, p1.ToArray()), Tuple.Create(s2, p2.ToArray()) })
        {
            Write(site.Item1, site.Item2);
        }
    }

    // uprising: a rope/trail renderer
    const string TrailLockPattern = "8B 8E A0 00 00 00 8B 01 8B 50 0C 6A 00 53 FF D2 33 ED 85 FF 8B D8 89 6C 24 54 0F 8E";

    static uint FindTrailLock(byte[] img)
    {
        uint m = FindUnique(img, TrailLockPattern);
        if (m == 0) return 0;
        int o = (int)(m - ImageBase);
        // sub esp,1E4h / push ebx / push esi / mov esi,ecx at the start
        bool prologue = img[o - 0xA6] == 0x81 && img[o - 0xA5] == 0xEC && BitConverter.ToUInt32(img, o - 0xA4) == 0x1E4
                        && img[o - 0xA0] == 0x53 && img[o - 0x9F] == 0x56 && img[o - 0x9E] == 0x8B && img[o - 0x9D] == 0xF1;
        bool count = img[o - 0x30] == 0x89 && img[o - 0x2F] == 0x96 && BitConverter.ToUInt32(img, o - 0x2E) == 0x94;
        return prologue && count ? m + 0x10 : 0;
    }

    static void PatchTrailLock(uint site, uint stubVa)
    {
        var s = new Asm(stubVa);
        s.E(0x85, 0xC0); s.J(0x74, "fail");                          // test eax,eax / jz fail
        s.E(0x8B, 0xD8, 0x33, 0xED, 0x85, 0xFF, 0xC3);                // original: mov ebx,eax / xor ebp,ebp / test edi,edi / ret
        s.L("fail");
        s.E(0x83, 0xC4, 0x04);                                        // drop our return address
        s.E(0xC7, 0x86, 0x94, 0, 0, 0, 0, 0, 0, 0);                   // mov dword [esi+94h],0 (nothing to draw)
        s.E(0x5D, 0x5F, 0x5E, 0x5B, 0x81, 0xC4, 0xE4, 0x01, 0, 0, 0xC3);   // pop ebp,edi,esi,ebx / add esp,1E4h / ret
        Write(stubVa, s.Done(0x40));
        var p = new List<byte> { 0xE8 }; p.AddRange(BitConverter.GetBytes(stubVa - (site + 5))); p.Add(0x90);
        Write(site, p.ToArray());
    }

    // tw/kw (#25): floating text
    class FloatTextSites { public uint Add, Update; public bool Ra3; }
    static FloatTextSites FindFloatingText(byte[] img)
    {
        // update: mov esi,ecx / mov ecx,[client] / mov eax,[ecx] / push edi / call [eax+78h] / mov
        uint u = FindUnique(img, "8B F1 8B 0D ?? ?? ?? ?? 8B 01 57 FF 50 78 8B F8 39 7E 0C 0F 84 ?? ?? ?? ?? 89 7E 0C");
        // add: mov ecx,[client] / mov eax,[ecx] / fstp [ebp+8] / call [eax+78h] / test / mov
        uint a = FindUnique(img, "8B 0D ?? ?? ?? ?? 8B 01 D9 5D 08 FF 50 78 85 C0 89 45 10 DB 45 10");
        if (u != 0 && a != 0) return new FloatTextSites { Update = u + 8, Add = a + 6 };
        // ra3: mov esi,ecx / mov ecx,[client] / mov eax,[ecx] / mov edx,[eax+74h] / call edx / mov
        u = FindUnique(img, "8B F1 8B 0D ?? ?? ?? ?? 8B 01 8B 50 74 FF D2 8B D8 39 5E ?? 0F 84 ?? ?? ?? ?? 89 5E");
        // add: mov ecx,[client] / mov edx,[ecx] / mov eax,[edx+74h] / call eax / test / mov
        a = FindUnique(img, "8B 0D ?? ?? ?? ?? 8B 11 8B 42 74 FF D0 85 C0 89 44 24 ?? DB 44 24 ?? 7D 06 D8 05 ?? ?? ?? ?? D9 05 ?? ?? ?? ?? D8 4C 24");
        if (u != 0 && a != 0) return new FloatTextSites { Update = u + 8, Add = a + 6, Ra3 = true };
        return null;
    }

    static void PatchFloatingText(FloatTextSites f, uint fpsVa, uint stubVa)
    {
        WriteArtClock(stubVa, fpsVa, true);
        if (f.Ra3)
        {
            foreach (uint site in new[] { f.Update, f.Add })
                Write(site, new byte[] { 0xE8 }.Concat(BitConverter.GetBytes(stubVa - (site + 5))).Concat(new byte[] { 0x90, 0x90 }).ToArray());
            return;
        }
        // mov eax,[ecx] / push edi / call [eax+78h] -> push edi / call stub
        Write(f.Update, new byte[] { 0x57, 0xE8 }.Concat(BitConverter.GetBytes(stubVa - (f.Update + 6))).ToArray());
        // mov eax,[ecx] / fstp [ebp+8] / call [eax+78h] -> fstp [ebp+8] / call stub
        Write(f.Add, new byte[] { 0xD9, 0x5D, 0x08, 0xE8 }.Concat(BitConverter.GetBytes(stubVa - (f.Add + 8))).ToArray());
    }

    // tw/kw (#24): the audio manager's per-frame update admits queued requests
    const string AudioUpdateTailPattern = "8B 8E 6C 02 00 00 E8 ?? ?? ?? ?? 8B 4E 30 3B CB 74 ?? F3 0F 2C 46 34 50 E8 ?? ?? ?? ?? 8B CE E8 ?? ?? ?? ?? " +
        "8B CE E8 ?? ?? ?? ?? 8D 45 F8 50 8B CE E8 ?? ?? ?? ?? 8D 45 F8 50 8B CE E8 ?? ?? ?? ?? 8B CE E8 ?? ?? ?? ??";

    static uint FindAudioUpdateSlot(byte[] img, out uint fn)
    {
        fn = 0;
        uint tail = FindUnique(img, AudioUpdateTailPattern);
        if (tail == 0) return 0;
        uint f = tail - 0x12A;
        int fo = (int)(f - ImageBase);
        if (!(img[fo] == 0x55 && img[fo + 1] == 0x8B && img[fo + 2] == 0xEC && img[fo + 3] == 0xA1)) return 0;
        // the one place outside the code that holds its address: the vtable slot
        int end = TextEnd(img);
        var slots = new List<uint>();
        for (int i = end; i + 4 <= img.Length; i += 4) if (BitConverter.ToUInt32(img, i) == f) slots.Add(ImageBase + (uint)i);
        if (slots.Count != 1) return 0;
        fn = f;
        return slots[0];
    }

    static void PatchAudioUpdate(uint slot, uint fn, int fps, uint fpsVa, uint accVa, uint stubVa)
    {
        Write(stubVa, VisualGate(stubVa, fn, accVa, fpsVa + FrameRuntime.Step30));
        Write(slot, BitConverter.GetBytes(stubVa));
    }

    // tw/kw: StreamDraw::Stream
    const string StreamUpdatePattern = "8B F1 E8 ?? ?? ?? ?? 8B 46 50 89 46 4C 8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 89 46 50 2B 46 4C";

    static uint FindStreamUpdate(byte[] img)
    {
        uint m = FindUnique(img, StreamUpdatePattern);
        if (m == 0) return 0;
        // cmp byte [esi+55h],0 / je / mov ecx,esi / call add point
        int o = (int)(m - ImageBase) + 0x39;
        byte[] want = { 0x80, 0x7E, 0x55, 0x00, 0x74, 0x07, 0x8B, 0xCE, 0xE8 };
        for (int i = 0; i < want.Length; i++) if (img[o + i] != want[i]) return 0;
        return m + 0x39 + 8;
    }

    static void PatchStreamUpdate(byte[] img, uint site, uint fpsVa, uint stubVa)
    {
        // add a point only when the 30hz frame moved since the last update
        var s = new Asm(stubVa);
        WhenArtAdvances(s, fpsVa, "add");
        s.E(0xC3);
        s.L("add"); s.Rel(0xE9, CallTarget(img, site));               // jmp add point
        Write(stubVa, s.Done(0x40));
        Write(site + 1, BitConverter.GetBytes(stubVa - (site + 5)));
    }

    // seconds turned into frames with the render fps setting
    static List<uint> FindFpsFrameReads(byte[] img, uint render, List<uint> pacing)
    {
        var list = new List<uint>();
        if (render == 0) return list;
        int end = TextEnd(img);
        Func<int, uint> dw = o => BitConverter.ToUInt32(img, o);
        // getFrame: mov ecx,[client] / mov r,[ecx] / call [r+78h]
        var count = new Dictionary<uint, int>();
        for (int i = 0x1000; i < end - 16; i++)
        {
            if (img[i] != 0x8B || img[i + 1] != 0x0D) continue;
            if (Slot(img, i + 6) == 0) continue;
            uint g = dw(i + 2); int c; count.TryGetValue(g, out c); count[g] = c + 1;
        }
        if (count.Count == 0) return list;
        uint client = count.OrderByDescending(kv => kv.Value).First().Key;
        var callEnds = new HashSet<int>(); var callStarts = new HashSet<int>(); var spans = new List<int[]>();
        for (int i = 0x1000; i < end - 16; i++)
            if (img[i] == 0x8B && img[i + 1] == 0x0D && dw(i + 2) == client) { int e = Slot(img, i + 6); if (e != 0) { callEnds.Add(e); callStarts.Add(i); spans.Add(new[] { i, e }); } }
        Func<int, bool> afterFrame = o => { for (int k = o - 40; k <= o; k++) if (callEnds.Contains(k)) return true; return false; };
        // render reads: mov eax,[r] / mov r32,[r] / fild [r] / cmp r32,[r]. o = operand offset
        Func<int, bool> isRead = o => img[o - 1] == 0xA1 || (img[o - 2] == 0x8B || img[o - 2] == 0xDB || img[o - 2] == 0x3B || img[o - 2] == 0xF7
            || img[o - 3] == 0x0F && img[o - 2] == 0xAF) && (img[o - 1] & 0xC7) == 0x05;   // + mul/div/imul [fps]
        var reads = new List<int>();
        byte[] R = BitConverter.GetBytes(render);
        for (int o = 0x1002; o < end - 4; o++)
            if (img[o] == R[0] && img[o + 1] == R[1] && img[o + 2] == R[2] && img[o + 3] == R[3] && isRead(o)) reads.Add(o);
        var pick = new HashSet<int>();
        // the read and its sign-test partner a few bytes away
        Action<int> take = o => { foreach (int r in reads) if (Math.Abs(r - o) <= 12) pick.Add(r); };
        foreach (int o in reads) if (afterFrame(o - (img[o - 1] == 0xA1 ? 1 : img[o - 3] == 0x0F ? 3 : 2))) take(o);
        // mov r,[fps] right before the getFrame call
        foreach (int o in reads)
            if (img[o - 2] == 0x8B && (spans.Any(sp => sp[0] < o && o < sp[1]) || Enumerable.Range(o + 4, 5).Any(callStarts.Contains))) take(o);
        // frame budget timers
        byte[] Rb = BitConverter.GetBytes(render);
        foreach (uint m in FindAll(img, "C7 06 ?? ?? ?? ?? 89 ?? 04 89 46 08 DB 05 " + string.Join(" ", Rb.Select(x => x.ToString("X2")))))
        {
            int mo = (int)(m - ImageBase);
            uint vt = dw(mo + 2);
            if (vt < ImageBase || vt - ImageBase + 8 > img.Length) continue;
            uint upd = dw((int)(vt - ImageBase) + 4);
            if (upd < ImageBase + 0x1000 || upd >= ImageBase + (uint)end) continue;
            int uo = (int)(upd - ImageBase);
            bool frames = false;
            for (int k = uo; k < uo + 0x30 && !frames; k++) frames = callEnds.Contains(k);
            if (frames) take(mo + 14);
        }
        // globals built from the fps
        var writers = new Dictionary<uint, List<int>>();
        for (int i = 0x1000; i < end - 8; i++)
        {
            int o = img[i] == 0xA3 ? i + 1 : img[i] == 0x89 && (img[i + 1] & 0xC7) == 0x05 ? i + 2 : -1;
            if (o < 0) continue;
            uint g = dw(o);
            if (g == render || g < ImageBase + (uint)end) continue;
            List<int> w; if (!writers.TryGetValue(g, out w)) writers[g] = w = new List<int>(); w.Add(o);
        }
        foreach (var kv in writers)
        {
            // fps reads feeding this writer
            var feed = new List<int>();
            foreach (int wo in kv.Value)
                foreach (int r in reads)
                    if (r < wo && r > wo - 0xB0)
                    {
                        bool cut = false;
                        for (int k = r; k < wo - 1 && !cut; k++) cut = (img[k] == 0xC3 || img[k] == 0xCC) && (img[k + 1] == 0x51 || img[k + 1] == 0x55 || img[k + 1] == 0x56 || img[k + 1] == 0xCC);
                        if (!cut) feed.Add(r);
                    }
            if (feed.Count == 0) continue;
            // every other memory use of g
            byte[] G = BitConverter.GetBytes(kv.Key);
            var uses = new List<int>();
            for (int o = 0x1002; o < end - 4; o++)
                if (img[o] == G[0] && img[o + 1] == G[1] && img[o + 2] == G[2] && img[o + 3] == G[3] && !kv.Value.Contains(o) && (img[o - 1] & 0xC7) == 0x05 && ModRmOps.Contains(img[o - 2])) uses.Add(o);
            if (uses.Count != 1) continue;
            int u = uses[0];
            bool divOrCmp = img[u - 2] == 0xF7 && (img[u - 1] == 0x35 || img[u - 1] == 0x3D) || img[u - 2] == 0x3B;
            if (!divOrCmp || !afterFrame(u - 2)) continue;
            foreach (int r in feed) pick.Add(r);
        }
        foreach (int o in pick.OrderBy(x => x))
        {
            uint va = ImageBase + (uint)o;
            if (!pacing.Contains(va)) list.Add(va);
        }
        return list;
    }

    // opcodes that take a modrm byte (so 3D in cmp eax,imm32 isn't mistaken for one)
    static readonly HashSet<byte> ModRmOps = new HashSet<byte> { 0x01, 0x03, 0x0B, 0x23, 0x29, 0x2B, 0x33, 0x39, 0x3B, 0x81, 0x83, 0x89, 0x8B, 0x8D, 0xC7, 0xD8, 0xD9, 0xDB, 0xDC, 0xDD, 0xF7, 0xFF };

    // end of a getFrame call starting at i
    static int Slot(byte[] img, int i)
    {
        if (img[i] == 0x8B && img[i + 1] >= 0xC0 && (img[i + 2] != 0x8B || (img[i + 3] & 0xC7) == 0x01)) i += 2;   // mov r,r in between
        if (img[i] != 0x8B || (img[i + 1] & 0xC7) != 0x01) return 0;          // mov r,[ecx]
        int r = (img[i + 1] >> 3) & 7;
        for (int k = i + 2; k < i + 12; k++)
        {
            if (img[k] == 0xFF && img[k + 1] == 0x50 + r && img[k + 2] == 0x78) return k + 3;            // call [r+78h]
            if (img[k] == 0x8B && (img[k + 1] & 0xC7) == 0x40 + r && img[k + 2] == 0x74)                    // mov r2,[r+74h]
            {
                int r2 = (img[k + 1] >> 3) & 7;
                for (int j = k + 3; j < k + 18; j++) if (img[j] == 0xFF && img[j + 1] == 0xD0 + r2) return j + 2;
            }
        }
        return 0;
    }

    // blinks keyed off the low bits of getFrame
    class Blinks { public byte Slot; public int Len; public uint TimerInit, TimerUpdate, TintInstall9; public List<uint> Sites = new List<uint>(), Tint = new List<uint>(), TintLen = new List<uint>(); }

    // the tint callers that size the envelope with the fps float
    static void FindTintLengths(byte[] img, Blinks b, uint tset, int window)
    {
        uint render = FindRenderFps(img), fpsFloat = 0;
        foreach (uint m in FindAll(img, "51 A1 ?? ?? ?? ?? DB 05 ?? ?? ?? ?? 85 C0 7D 06 D8 05 ?? ?? ?? ?? D9 1D ?? ?? ?? ?? 59 C3"))
        {
            int o = (int)(m - ImageBase);
            if (BitConverter.ToUInt32(img, o + 2) == render && BitConverter.ToUInt32(img, o + 8) == render) fpsFloat = fpsFloat == 0 ? BitConverter.ToUInt32(img, o + 24) : uint.MaxValue;
        }
        if (fpsFloat == 0 || fpsFloat == uint.MaxValue) return;
        int end = TextEnd(img);
        for (int i = 0x1000; i < end - 5; i++)
        {
            if (img[i] != 0xE8 || CallTarget(img, ImageBase + (uint)i) != tset) continue;
            for (int k = i - window; k < i; k++)
                if ((img[k] == 0xD9 && img[k + 1] == 0x05 || img[k] == 0xD8 && img[k + 1] == 0x0D) && BitConverter.ToUInt32(img, k + 2) == fpsFloat && !b.TintLen.Contains(ImageBase + (uint)k + 2))
                    b.TintLen.Add(ImageBase + (uint)k + 2);
        }
    }

    static Blinks FindBlinks(byte[] img)
    {
        var b = new Blinks();
        // c&c3: mov ecx,[client] / mov eax,[ecx] / call [eax+78h] / test al,4 or 1
        foreach (string t in new[] { "A8 04", "A8 01" })
            foreach (uint m in FindAll(img, "8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 " + t)) b.Sites.Add(m + 6);
        // tw/kw tint envelope
        uint tset = FindUnique(img, "55 8B EC 56 8B F1 8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 8B 4D 08 8B 55 0C 03 C8");
        uint tins = FindUnique(img, "8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 39 46 3C 76");
        uint tply = FindUnique(img, "8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 83 65 F0 00 8B D8");
        if (tset != 0 && tins != 0 && tply != 0) b.Tint.AddRange(new[] { tset + 12, tins + 6, tply + 6 });
        // some callers set those lengths as seconds * the client fps float
        if (b.Tint.Count > 0) FindTintLengths(img, b, tset, 0x90);
        // tw/kw model timer
        uint tup = FindUnique(img, "8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 8B D0 8D 8B ?? ?? 00 00 2B 11");
        if (tup != 0)
        {
            ushort off = BitConverter.ToUInt16(img, (int)(tup - ImageBase) + 15);
            string o = (off & 0xFF).ToString("X2") + " " + (off >> 8).ToString("X2");
            uint tin = FindUnique(img, "8B 0D ?? ?? ?? ?? 8B 01 83 C4 10 FF 50 78 89 86 " + o + " 00 00");
            if (tin != 0) { b.TimerInit = tin + 6; b.TimerUpdate = tup + 6; }
        }
        if (b.Sites.Count > 0 || b.Tint.Count > 0 || b.TimerUpdate != 0) { b.Slot = 0x78; b.Len = 5; return b; }
        // ra3: mov ecx,[client] / mov edx,[ecx] / mov eax,[edx+74h] / call eax / test al,1
        foreach (uint m in FindAll(img, "8B 0D ?? ?? ?? ?? 8B 11 8B 42 74 FF D0 A8 01")) b.Sites.Add(m + 6);
        b.Slot = 0x74; b.Len = 7;
        // ra3/uprising tint envelope
        uint rset = FindUnique(img, "56 8B F1 8B 0D ?? ?? ?? ?? 8B 01 8B 50 74 FF D2 8B 4C 24 08 8B 54 24 0C");
        uint rply = FindUnique(img, "8B 0D ?? ?? ?? ?? 8B 01 8B 50 74 FF D2 39 46 3C");
        uint rins = FindUnique(img, "8B 0D ?? ?? ?? ?? 89 44 24 ?? 8B 11 8B 42 74 56 57 FF D0 8B D8");
        if (rset != 0 && rply != 0 && rins != 0)
        {
            b.Tint.AddRange(new[] { rset + 9, rply + 6 });
            b.TintInstall9 = rins + 10;
            FindTintLengths(img, b, rset, 0x120);
        }
        return b;
    }

    static void PatchBlinks(Blinks b, uint fpsVa, uint stubVa, uint thirtyVa)
    {
        WriteArtClock(stubVa, fpsVa, false);
        foreach (uint site in b.Sites)
        {
            var p = new List<byte> { 0xE8 }; p.AddRange(BitConverter.GetBytes(stubVa - (site + 5)));
            while (p.Count < b.Len) p.Add(0x90);
            Write(site, p.ToArray());
        }
        if (b.TimerUpdate != 0)
        {
            Write(b.TimerUpdate, new byte[] { 0xE8 }.Concat(BitConverter.GetBytes(stubVa - (b.TimerUpdate + 5))).ToArray());
            // mov eax,[ecx] / add esp,10h / call [eax+78h] -> add esp,10h / call stub
            Write(b.TimerInit, new byte[] { 0x83, 0xC4, 0x10, 0xE8 }.Concat(BitConverter.GetBytes(stubVa - (b.TimerInit + 8))).ToArray());
        }
        {
            foreach (uint site in b.Tint)
            {
                var p = new List<byte> { 0xE8 }; p.AddRange(BitConverter.GetBytes(stubVa - (site + 5)));
                while (p.Count < b.Len) p.Add(0x90);
                Write(site, p.ToArray());
            }
            // ra3 install: mov edx,[ecx] / mov eax,[edx+74h] / push esi / push edi / call eax -> push
            if (b.TintInstall9 != 0)
                Write(b.TintInstall9, new byte[] { 0x56, 0x57, 0xE8 }.Concat(BitConverter.GetBytes(stubVa - (b.TintInstall9 + 7))).Concat(new byte[] { 0x90, 0x90 }).ToArray());
            // callers that size the envelope with the fps float read 30.0 (#28)
            if (b.TintLen.Count > 0)
            {
                Write(thirtyVa, BitConverter.GetBytes(30f));
                Redirect(b.TintLen, thirtyVa);
            }
        }
    }

    // ra3/uprising
    class PulseSite { public uint Fn, Sine, Call, Client; }

    static PulseSite FindPulse(byte[] img)
    {
        uint fn = FindUnique(img, "83 EC 08 56 8B F1 83 86 ?? ?? 00 00 FF 79 0A C7 86 ?? ?? 00 00 00 00 00 00 A1");
        uint sine = FindUnique(img, "8B 0D ?? ?? ?? ?? D9 5C 24 0C 8B 11 8B 42 74 FF D0");
        if (fn == 0 || sine == 0 || sine < fn || sine > fn + 0x100) return null;
        int end = TextEnd(img);
        var calls = new List<uint>();
        for (int i = 0x1000; i < end - 5; i++)
        {
            if (img[i] != 0xE8 || CallTarget(img, ImageBase + (uint)i) != fn) continue;
            // the drawable update: the flash's div [fps/2] a little before
            bool flash = false;
            for (int k = i - 0x100; k < i && !flash; k++) flash = img[k] == 0xF7 && img[k + 1] == 0x35;
            if (flash) calls.Add(ImageBase + (uint)i);
        }
        if (calls.Count != 1) return null;
        return new PulseSite { Fn = fn, Sine = sine + 10, Call = calls[0], Client = BitConverter.ToUInt32(img, (int)(sine - ImageBase) + 2) };
    }

    static void PatchPulse(PulseSite p, uint fpsVa, uint stubVa)
    {
        uint frameStub = stubVa + 0x40;
        WriteArtClock(frameStub, fpsVa, false);
        var g = new Asm(stubVa);
        WhenArtAdvances(g, fpsVa, "run");
        g.E(0xC3);
        g.L("run"); g.Rel(0xE9, p.Fn);
        Write(stubVa, g.Done(0x40));
        Write(p.Call + 1, BitConverter.GetBytes(stubVa - (p.Call + 5)));
        // mov edx,[ecx] / mov eax,[edx+74h] / call eax -> call frameStub / nop / nop
        Write(p.Sine, new byte[] { 0xE8 }.Concat(BitConverter.GetBytes(frameStub - (p.Sine + 5))).Concat(new byte[] { 0x90, 0x90 }).ToArray());
    }

    // effect timers with lengths from the game data
    static readonly string[][] ElapsedSites = {
        new[] { "8B 7E 04 FF D2 2B 47 2C 3B 46 10 72", "5", "6" },          // ra3: delay before the attached thing starts
        new[] { "8B 7E 04 FF 50 78 2B 47 2C 3B 46 10 72", "6", "6" },       // tw/kw
        new[] { "8B 42 74 FF D0 2B C5 3B 46 0C 72", "5", "5" },             // ra3: delayed step
        new[] { "8B 01 FF 50 78 2B C7 3B 46 14", "5", "5" },                // tw/kw
        new[] { "8B 42 74 FF D0 2B C6 8B C8 85 C9 89 4C 24", "5", "6" },    // ra3: ribbon segment age
        new[] { "8B 58 2C 8B 01 FF 50 78 2B C3 8B C8 85 C9", "8", "6" } };  // tw/kw

    static List<uint> FindElapsedSites(byte[] img)
    {
        var l = new List<uint>();
        foreach (var s in ElapsedSites) { uint m = FindUnique(img, s[0]); if (m != 0) l.Add(m + uint.Parse(s[1])); }
        return l;
    }

    static void PatchElapsedSites(byte[] img, List<uint> sites, uint fpsVa, uint stubVa)
    {
        foreach (uint site in sites)
        {
            int o = (int)(site - ImageBase);
            int subLen = (img[o + 1] & 0xC0) == 0xC0 ? 2 : 3;   // sub eax,reg / sub eax,[reg+disp8]
            int total = 0;
            foreach (var s in ElapsedSites) { uint m = FindUnique(img, s[0]); if (m + uint.Parse(s[1]) == site) total = int.Parse(s[2]); }
            var a = new Asm(stubVa);
            for (int i = 0; i < subLen; i++) a.E(img[o + i]);
            a.E(0x52, 0x6B, 0xC0, 0x1E, 0x33, 0xD2, 0xF7, 0x35); a.D(fpsVa); a.E(0x5A);   // push edx / imul eax,eax,30 / xor edx,edx / div [fps] / pop
            for (int i = subLen; i < total; i++) a.E(img[o + i]);
            a.E(0xC3);
            Write(stubVa, a.Done(0x20));
            var p = new List<byte> { 0xE8 }; p.AddRange(BitConverter.GetBytes(stubVa - (site + 5)));
            while (p.Count < total) p.Add(0x90);
            Write(site, p.ToArray());
            stubVa += 0x20;
        }
    }

    // gpu particle removal
    class PfxCull { public uint Site, Time; }

    static PfxCull FindPfxCull(byte[] img, uint render)
    {
        uint m = FindUnique(img, "51 56 8B F1 E8 ?? ?? ?? ?? 0F AF 05 ?? ?? ?? ?? 85 C0 89 44 24 04 DB 44 24 04");
        if (m != 0)
        {
            uint fn = CallTarget(img, m + 4); int f = (int)(fn - ImageBase);
            if (img[f] != 0xA1 || img[f + 5] != 0xC3 || BitConverter.ToUInt32(img, (int)(m - ImageBase) + 12) != render) return null;
            return new PfxCull { Site = m + 4, Time = BitConverter.ToUInt32(img, f + 1) };
        }
        m = FindUnique(img, "A1 ?? ?? ?? ?? 0F AF 05 ?? ?? ?? ?? 85 C0 89 45 FC 56 8B F1");
        if (m == 0 || BitConverter.ToUInt32(img, (int)(m - ImageBase) + 8) != render) return null;
        return new PfxCull { Site = m, Time = BitConverter.ToUInt32(img, (int)(m - ImageBase) + 1) };
    }

    // ra3/uprising drawable glow
    class GlowSite { public uint Fn, Client; public int Copy; }

    static GlowSite FindGlow(byte[] img, PulseSite p)
    {
        if (p == null) return null;
        int c = (int)(p.Call - ImageBase) - 7;
        if (!(img[c - 4] == 0x85 && img[c - 3] == 0xC9 && img[c - 2] == 0x74 && img[c - 1] == 0x05 && img[c] == 0xE8)) return null;
        uint fn = CallTarget(img, p.Call - 7);
        int f = (int)(fn - ImageBase);
        // ra3: movsx eax,byte [ecx+x] / cmp eax,3
        if (img[f] == 0x0F && img[f + 1] == 0xBE && img[f + 2] == 0x41 && img[f + 4] == 0x83 && img[f + 5] == 0xF8 && img[f + 6] == 0x03)
            return new GlowSite { Fn = fn, Client = p.Client, Copy = 7 };
        if (img[f] == 0x8B && img[f + 1] == 0x41 && img[f + 3] == 0x83 && img[f + 4] == 0xEC && img[f + 6] == 0x83 && img[f + 8] == 0x03)
            return new GlowSite { Fn = fn, Client = p.Client, Copy = 6 };
        return null;
    }

    static void PatchGlow(byte[] img, GlowSite s, uint fpsVa, uint stubVa)
    {
        int f = (int)(s.Fn - ImageBase);
        var g = new Asm(stubVa);
        WhenArtAdvances(g, fpsVa, "run");
        g.E(0xC3);
        g.L("run");
        for (int i = 0; i < s.Copy; i++) g.E(img[f + i]);
        g.Rel(0xE9, s.Fn + (uint)s.Copy);
        Write(stubVa, g.Done(0x60));
        var p = new List<byte> { 0xE9 }; p.AddRange(BitConverter.GetBytes(stubVa - (s.Fn + 5)));
        while (p.Count < s.Copy) p.Add(0x90);
        Write(s.Fn, p.ToArray());
    }

    // tw/kw drawable fade/blend
    static List<uint> FindDrawableFadeFps(byte[] img, uint render)
    {
        var l = new List<uint>();
        uint a = FindUnique(img, "A1 ?? ?? ?? ?? 85 C0 59 D8 86 ?? ?? 00 00 D9 5D ?? D9 86 ?? ?? 00 00 D9 5D ?? DB 05 ?? ?? ?? ?? 7D 06 D8 05 ?? ?? ?? ?? 8B 86 ?? ?? 00 00 D8 4D");
        uint b = FindUnique(img, "A1 ?? ?? ?? ?? DB 05 ?? ?? ?? ?? 85 C0 7D 06 D8 05 ?? ?? ?? ?? 8B 86 ?? ?? 00 00 D8 8E ?? ?? 00 00 8B C8 85 C9 89 4D ?? DB 45");
        if (a == 0 || b == 0 || b < a || b > a + 0x100) return l;
        foreach (uint op in new[] { a + 1, a + 28, b + 1, b + 7 })
            if (BitConverter.ToUInt32(img, (int)(op - ImageBase)) == render) l.Add(op); else return new List<uint>();
        return l;
    }

    // radar / group marker fade
    class RadarFade { public uint Fn, Call, Site, Client; public byte Slot; public bool PushEdi; public ushort ArgBytes; }

    static RadarFade FindRadarFade(byte[] img)
    {
        var r = new RadarFade();
        // tw/kw: push ebp / mov ebp,esp / sub esp,0Ch / push ebx,esi,edi / mov edi,ecx / mov
        uint m = FindUnique(img, "55 8B EC 83 EC 0C 53 56 57 8B F9 8B 0D ?? ?? ?? ?? 8B 01 FF 50 78 DB 05 ?? ?? ?? ?? 8B D8 A1");
        if (m != 0)
        {
            r.Fn = m; r.Site = m + 17; r.Client = BitConverter.ToUInt32(img, (int)(m - ImageBase) + 13); r.Slot = 0x78; r.ArgBytes = 4;
            // leave / ret 4 then the next function (+E0h in tw 1.9/1.10, kw 1.2/1.3)
            int e = (int)(m - ImageBase) + 0xDF;
            if (!(img[e] == 0xC9 && img[e + 1] == 0xC2 && img[e + 2] == 0x04 && img[e + 3] == 0x00)) return null;
        }
        else
        {
            // ra3: sub esp,0Ch / push ebp,esi / mov esi,ecx / mov ecx,[client] / mov eax,[ecx] / mov
            m = FindUnique(img, "83 EC 0C 55 56 8B F1 8B 0D ?? ?? ?? ?? 8B 01 8B 50 74 57 FF D2 8B E8 A1");
            if (m == 0) return null;
            r.Fn = m; r.Site = m + 13; r.Client = BitConverter.ToUInt32(img, (int)(m - ImageBase) + 9); r.Slot = 0x74; r.PushEdi = true;
            // pop edi,esi,ebp / add esp,0Ch / ret (+126h in ra3 1.12/1.13, uprising 1.0/1.1)
            int e = (int)(m - ImageBase) + 0x120;
            if (!(img[e] == 0x5F && img[e + 1] == 0x5E && img[e + 2] == 0x5D && img[e + 3] == 0x83 && img[e + 4] == 0xC4 && img[e + 5] == 0x0C && img[e + 6] == 0xC3)) return null;
        }
        int end = TextEnd(img), calls = 0;
        for (int i = 0x1000; i < end - 5; i++)
            if (img[i] == 0xE8 && CallTarget(img, ImageBase + (uint)i) == r.Fn) { r.Call = ImageBase + (uint)i; calls++; }
        return calls == 1 ? r : null;
    }

    static void PatchRadarFade(RadarFade r, uint fpsVa, uint stubVa)
    {
        uint frameStub = stubVa + 0x40;
        WriteArtClock(frameStub, fpsVa, false);
        var g = new Asm(stubVa);
        WhenArtAdvances(g, fpsVa, "run");
        if (r.ArgBytes != 0) { g.E(0xC2); g.E((byte)r.ArgBytes, (byte)(r.ArgBytes >> 8)); } else g.E(0xC3);   // ret n / ret
        g.L("run"); g.Rel(0xE9, r.Fn);
        Write(stubVa, g.Done(0x40));
        Write(r.Call + 1, BitConverter.GetBytes(stubVa - (r.Call + 5)));
        // tw: mov eax,[ecx] / call [eax+78h] -> call frameStub
        if (r.PushEdi) Write(r.Site, new byte[] { 0x57, 0xE8 }.Concat(BitConverter.GetBytes(frameStub - (r.Site + 6))).Concat(new byte[] { 0x90, 0x90 }).ToArray());
        else Write(r.Site, new byte[] { 0xE8 }.Concat(BitConverter.GetBytes(frameStub - (r.Site + 5))).ToArray());
    }

    // tw/kw turret bones
    class TurretSite { public uint Site, Engine; public int Len; public byte Off, Slot; public bool Keep; }

    static TurretSite FindTurretInterp(byte[] img)
    {
        // tw/kw: mov eax,[engine] / movss xmm0,[eax+48h] / mov eax,[edi+0Ch] / mov ebx,[eax+140h]
        uint m = FindUnique(img, "A1 ?? ?? ?? ?? F3 0F 10 40 48 8B 47 0C 8B 98 40 01 00 00");
        if (m != 0) return new TurretSite { Site = m, Engine = BitConverter.ToUInt32(img, (int)(m - ImageBase) + 1), Len = 10, Off = 0x48, Slot = 0x78 };
        // ra3: mov eax,[engine] / mov ebp,[ecx+138h] / test ebp,ebp / movss xmm0,[eax+60h] / movss
        m = FindUnique(img, "A1 ?? ?? ?? ?? 8B A9 38 01 00 00 85 ED F3 0F 10 40 60 F3 0F 11 44 24 ?? 74");
        if (m != 0) return new TurretSite { Site = m + 13, Engine = BitConverter.ToUInt32(img, (int)(m - ImageBase) + 1), Len = 5, Off = 0x60, Slot = 0x74, Keep = true };
        return null;
    }

    // the client global: the one most getFrame calls go through
    static uint FindClient(byte[] img)
    {
        var count = new Dictionary<uint, int>();
        int end = TextEnd(img);
        for (int i = 0x1000; i < end - 24; i++)
        {
            if (img[i] != 0x8B || img[i + 1] != 0x0D || Slot(img, i + 6) == 0) continue;
            uint g = BitConverter.ToUInt32(img, i + 2); int c;
            count.TryGetValue(g, out c); count[g] = c + 1;
        }
        return count.Count == 0 ? 0 : count.OrderByDescending(kv => kv.Value).First().Key;
    }

    static void PatchTurretInterp(byte[] img, TurretSite t, SchedSite sched, uint data, uint stubVa, bool batches = false)
    {
        uint site = t.Site, engine = t.Engine, client = FindClient(img);
        if (client == 0) return;
        uint gFrame = data, gInOne = data + 4, gShift = data + 5, gTime = data + 8, one = data + 0x10, almost = data + 0x14, tickMs = data + 0x18;
        Write(one, BitConverter.GetBytes(1f));
        Write(almost, BitConverter.GetBytes(0.9999f));
        Write(tickMs, BitConverter.GetBytes(sched.Tick / 3f));      // tick is in 1/3 ms
        Write(gFrame, BitConverter.GetBytes(uint.MaxValue));
        var a = new Asm(stubVa);
        if (t.Keep) a.E(0x9C, 0x50);                                        // pushfd / push eax
        a.E(0x51, 0x52, 0x8B, 0x0D); a.D(client);                          // push ecx / push edx / mov ecx,[client]
        a.E(0x8B, 0x01, 0xFF, 0x50, t.Slot);                                // eax = getFrame()
        a.E(0x3B, 0x05); a.D(gFrame); a.J(0x74, "done");                    // decided this frame already
        a.E(0xA3); a.D(gFrame);
        if (batches)
        {
            // with stock batches interp runs 1/2..1 and the next tick starts before it reaches 1.0
            a.E(0xA1); a.D(engine); a.E(0x83, 0x78, sched.Phase, 0x06); a.J(0x75, "notone");   // cmp dword [eax+phase],6
        }
        else
        {
            a.E(0xA1); a.D(engine); a.E(0xF3, 0x0F, 0x10, 0x40, t.Off);     // xmm0 = interp
            a.E(0x0F, 0x2E, 0x05); a.D(one); a.J(0x7A, "notone"); a.J(0x75, "notone");   // ucomiss xmm0,[1.0]
        }
        a.E(0x80, 0x3D); a.D(gInOne); a.E(0x00); a.J(0x75, "noshift");      // already in this 1.0 run
        a.E(0xC6, 0x05); a.D(gInOne); a.E(0x01);
        a.E(0xC6, 0x05); a.D(gShift); a.E(0x01);
        a.Rel(0xE8, sched.TimeFn); a.E(0xA3); a.D(gTime);                  // completion time (ms)
        a.J(0xEB, "done");
        a.L("notone"); a.E(0xC6, 0x05); a.D(gInOne); a.E(0x00);
        a.L("noshift"); a.E(0xC6, 0x05); a.D(gShift); a.E(0x00);
        a.L("done");
        a.E(0x80, 0x3D); a.D(gShift); a.E(0x00); a.J(0x74, "frac");
        a.E(0xF3, 0x0F, 0x10, 0x05); a.D(one); a.J(0xEB, "out");           // movss xmm0,[1.0]
        a.L("frac");
        a.Rel(0xE8, sched.TimeFn); a.E(0x2B, 0x05); a.D(gTime);            // eax = ms since completion
        a.E(0xF3, 0x0F, 0x2A, 0xC0);                                        // cvtsi2ss xmm0,eax
        a.E(0xF3, 0x0F, 0x5E, 0x05); a.D(tickMs);                           // divss
        a.E(0xF3, 0x0F, 0x5D, 0x05); a.D(almost);                           // minss
        a.L("out"); a.E(0x5A, 0x59);                                        // pop edx / pop ecx
        if (t.Keep) a.E(0x58, 0x9D);                                        // pop eax / popfd
        a.E(0xC3);
        Write(stubVa, a.Done(0xB8));
        Write(site, new byte[] { 0xE8 }.Concat(BitConverter.GetBytes(stubVa - (site + 5))).Concat(Enumerable.Repeat((byte)0x90, t.Len - 5)).ToArray());
    }

    // ra3/uprising
    class ToppleSite { public uint Hook; public int DrawOff, FlagOff; }

    static ToppleSite FindTopple(byte[] img)
    {
        // ToppleUpdate::update
        uint h = FindUnique(img, "83 EC 4C 57 8B F9 8B 47 2C 85 C0 0F 84 ?? ?? ?? ?? 83 F8 02 0F 84 ?? ?? ?? ?? 83 7F 38 00 53 8B 5F F8");
        // where the template flags are copied into the drawable
        uint f = FindUnique(img, "C1 E9 04 02 C9 02 C9 32 8F ?? ?? 00 00 6A 3C 80 E1 04 30 8F ?? ?? 00 00 8B 56 04 8B 8A ?? ?? 00 00 8B 86 ?? ?? 00 00");
        if (h == 0 || f == 0) return null;
        int o = (int)(f - ImageBase);
        return new ToppleSite { Hook = h + 26, FlagOff = BitConverter.ToInt32(img, o + 9), DrawOff = BitConverter.ToInt32(img, o + 35) };
    }

    static void PatchTopple(ToppleSite t, uint stubVa)
    {
        var a = new Asm(stubVa);
        a.E(0x50, 0x8B, 0x47, 0xF8, 0x85, 0xC0); a.J(0x74, "skip");          // push eax / mov eax,[edi-8] / test / jz
        a.E(0x8B, 0x80); a.D((uint)t.DrawOff); a.E(0x85, 0xC0); a.J(0x74, "skip");   // mov eax,[eax+draw] / test / jz
        a.E(0x80, 0xA0); a.D((uint)t.FlagOff); a.E(0xFB);                     // and byte [eax+flag],0FBh
        a.L("skip"); a.E(0x58);                                               // pop eax
        a.E(0x83, 0x7F, 0x38, 0x00, 0x53);                                    // original: cmp dword [edi+38h],0 / push ebx
        a.Rel(0xE9, t.Hook + 5);
        Write(stubVa, a.Done(0x40));
        Write(t.Hook, new byte[] { 0xE9 }.Concat(BitConverter.GetBytes(stubVa - (t.Hook + 5))).ToArray());
    }

    // ra3/uprising
    const string SwayPattern = "8B 0D ?? ?? ?? ?? 8B 01 8B 50 74 55 FF D2 8B E8 39 AE ?? ?? ?? ?? 0F 84 ?? ?? ?? ?? 8B 8F ?? ?? ?? ?? E8 ?? ?? ?? ?? 89 A8 ?? ?? ?? ?? 8B 46 04 8B 48 04 8B 41 ?? 83 C0 FF 83 F8 07 77 ?? FF 24 85";

    class SwaySite { public uint Guard, Skip, Alloc, LocoOff; public List<uint> Calls = new List<uint>(), AllocSites = new List<uint>(); }

    static SwaySite FindSway(byte[] img)
    {
        uint m = FindUnique(img, SwayPattern);
        if (m == 0) return null;
        int o = (int)(m - ImageBase), end = TextEnd(img);
        // push ebx / push edi / mov edi,ecx at the start
        if (!(img[o - 0x31] == 0x53 && img[o - 0x30] == 0x57 && img[o - 0x2F] == 0x8B && img[o - 0x2E] == 0xF9)) return null;
        var s = new SwaySite { Guard = m + 8, Skip = (uint)(m + 28 + BitConverter.ToInt32(img, o + 24)) };
        // the skip label returns bl: pop ebp / pop esi / pop edi / mov al,bl / pop ebx / ret 4
        int k = (int)(s.Skip - ImageBase);
        if (!(img[k] == 0x5D && img[k + 1] == 0x5E && img[k + 2] == 0x5F && img[k + 3] == 0x8A && img[k + 4] == 0xC3)) return null;
        // the case blocks: mov ecx,edi / call sway function
        for (int i = o + 0x45; i < o + 0xB0; i++)
            if (img[i] == 0x8B && img[i + 1] == 0xCF && img[i + 2] == 0xE8) s.Calls.Add(ImageBase + (uint)i + 2);
        if (s.Calls.Count < 3) return null;
        // every sway function starts
        uint ctor = 0;
        foreach (uint c in s.Calls)
        {
            uint f = CallTarget(img, c);
            int fo = (int)(f - ImageBase), a = -1;
            int p = -1;   // the push 70h
            for (int i = fo; i < fo + 0x20 && p < 0; i++)
            {
                if (img[i] != 0x83 || img[i + 1] != 0xBE || img[i + 6] != 0) continue;
                int j = i + 7 + (img[i + 7] >= 0x50 && img[i + 7] <= 0x57 ? 1 : 0);
                if (img[j] == 0x75 && img[j + 2] == 0x6A && img[j + 3] == 0x70 && img[j + 4] == 0xE8) { a = i; p = j + 2; }
            }
            if (a < 0) return null;
            uint loco = BitConverter.ToUInt32(img, a + 2), alloc = CallTarget(img, ImageBase + (uint)p + 2), ct = 0;
            for (int i = p + 7; i < p + 23; i++) if (img[i] == 0x8B && img[i + 1] == 0xC8 && img[i + 2] == 0xE8) { ct = CallTarget(img, ImageBase + (uint)i + 2); break; }
            if (ct == 0 || (s.LocoOff != 0 && (loco != s.LocoOff || alloc != s.Alloc || ct != ctor))) return null;
            s.LocoOff = loco; s.Alloc = alloc; ctor = ct;
        }
        // every place that makes a loco info
        int ctorCalls = 0;
        for (int i = 0x1000; i < end - 5; i++)
        {
            if (img[i] != 0xE8 || CallTarget(img, ImageBase + (uint)i) != ctor) continue;
            ctorCalls++;
            for (int j = i - 4; j > i - 24; j--)
                if (img[j] == 0x6A && img[j + 1] == 0x70 && img[j + 2] == 0xE8 && CallTarget(img, ImageBase + (uint)j + 2) == s.Alloc) { s.AllocSites.Add(ImageBase + (uint)j + 2); break; }
        }
        return ctorCalls == s.AllocSites.Count && ctorCalls >= 3 ? s : null;
    }

    static void PatchSway(byte[] img, SwaySite s, uint fpsVa, uint mem)
    {
        Func<uint, byte[]> u = BitConverter.GetBytes;
        uint frameStub = mem, cacheStub = mem + 0x20, allocStub = mem + 0x58, thunks = mem + 0xA0;   // up to +160h
        WriteArtClock(frameStub, fpsVa, true);
        // already stepped this 30hz frame: hand back the kept result
        var c = new Asm(cacheStub);
        c.E(0x8B, 0x87); c.D(s.LocoOff); c.E(0x85, 0xC0); c.J(0x74, "none");     // mov eax,[edi+loco] / test / jz
        c.E(0x8B, 0x4C, 0x24, 0x14);                                             // mov ecx,[esp+14h] (info)
        for (byte k = 0; k < 16; k += 4) c.E(0x8B, 0x50, (byte)(0x70 + k), 0x89, 0x51, k);   // mov edx,[eax+70h+k] / mov [ecx+k],edx
        c.E(0xB3, 0x01);                                                         // mov bl,1
        c.L("none"); c.Rel(0xE9, s.Skip);
        Write(cacheStub, c.Done(0x38));
        // alloc(70h) -> alloc(80h), our 16 bytes start zeroed (caller still does add esp,4)
        var a = new Asm(allocStub);
        a.E(0x68); a.D(0x80); a.Rel(0xE8, s.Alloc); a.E(0x83, 0xC4, 0x04);     // push 80h / call alloc / add esp,4
        a.E(0x85, 0xC0); a.J(0x74, "null");
        for (byte k = 0; k < 16; k += 4) a.E(0xC7, 0x40, (byte)(0x70 + k), 0, 0, 0, 0);   // mov dword [eax+70h+k],0
        a.L("null"); a.E(0xC3);
        Write(allocStub, a.Done(0x40));
        // sway function
        var done = new Dictionary<uint, uint>();
        foreach (uint site in s.Calls)
        {
            uint target = CallTarget(img, site), t;
            if (!done.TryGetValue(target, out t))
            {
                t = thunks + (uint)done.Count * 0x40;
                var th = new Asm(t);
                th.E(0x53, 0x8B, 0xD9, 0xFF, 0x74, 0x24, 0x0C, 0xFF, 0x74, 0x24, 0x0C);
                th.Rel(0xE8, target);
                th.E(0x8B, 0x44, 0x24, 0x0C, 0x8B, 0x8B); th.D(s.LocoOff); th.E(0x85, 0xC9); th.J(0x74, "out");
                for (byte k = 0; k < 16; k += 4) th.E(0x8B, 0x50, k, 0x89, 0x51, (byte)(0x70 + k));   // mov edx,[eax+k] / mov [ecx+70h+k],edx
                th.L("out"); th.E(0x5B, 0xC2, 0x08, 0x00);
                Write(t, th.Done(0x40));
                done[target] = t;
            }
            Write(site + 1, u(t - (site + 5)));
        }
        foreach (uint site in s.AllocSites) Write(site + 1, u(allocStub - (site + 5)));
        // mov edx,[eax+74h] / push ebp / call edx -> push ebp / call frame stub
        var g = new List<byte> { 0x55, 0xE8 }; g.AddRange(u(frameStub - (s.Guard + 6)));
        Write(s.Guard, g.ToArray());
        // je skip -> je cache stub
        Write(s.Guard + 16, u(cacheStub - (s.Guard + 20)));
    }

    // tw/kw: D3D9 4K & fullscreen stability fixes
    const string Cnc3EndScenePattern = "A1 ?? ?? ?? ?? 8B 08 53 53 53 53 50 FF 51 44 FF 05 ?? ?? ?? ?? 3B C3 7C 0E FF 05 ?? ?? ?? ?? 88 1D ?? ?? ?? ?? EB 07 C6 05 ?? ?? ?? ?? 01 3D 68 08 76 88 75 27 A1 ?? ?? ?? ?? 8B 08 50 FF 51 0C 3D 69 08 76 88 75 09 6A 01 E8 ?? ?? ?? ?? EB 16 68 C8 00 00 00 E8 ?? ?? ?? ?? EB 0A 3B C3 74 07 50 E8 ?? ?? ?? ?? 59";
    const string Cnc3SetDeviceResSwpPattern = "FF 15 ?? ?? ?? ?? 8B 45 FC 2B 45 F4 39 5D 18 75 10 6A 03 50 8B 45 F8 2B 45 F0 50 53 53 6A FF EB 0D 6A 06 50 8B 45 F8 2B 45 F0 50 53 53 53 FF 35 ?? ?? ?? ?? FF 15 ?? ?? ?? ?? 6A 01 E8";
    const string Cnc3ResetDevicePattern = "A1 ?? ?? ?? ?? 8B 08 68 ?? ?? ?? ?? 50 FF 51 40 FF 05 ?? ?? ?? ?? FF 05 ?? ?? ?? ?? 8B F0 3B F3 0F 84 96 00 00 00 53 68 ?? ?? ?? ?? 8D 4D F0 E8 ?? ?? ?? ?? 56 E8 ?? ?? ?? ?? 50 8D 4D F0 E8 ?? ?? ?? ?? 68 ?? ?? ?? ?? 8D 4D F0 E8 ?? ?? ?? ?? 83 3D ?? ?? ?? ?? 32 7C 3C 6A 01 89 1D ?? ?? ?? ?? E8";
    const string Cnc3FindDisplayModePattern = "83 3E 16 75 1F A1 ?? ?? ?? ?? 8B 08 6A 01 6A 15 6A 16 6A 01 6A 00 50 FF 51 24 85 C0 75 06 C7 07 15 00 00 00";

    class Cnc3ResetSite { public uint Site, PpAddr, FailCnt, CleanupVa; }

    static Cnc3ResetSite FindCnc3ResetDevice(byte[] img)
    {
        uint site = FindUnique(img, Cnc3ResetDevicePattern);
        if (site == 0) return null;
        Func<uint, uint> dw = va => BitConverter.ToUInt32(img, (int)(va - ImageBase));
        uint pp = dw(site + 0x08);
        uint fail = dw(site + 0x18);
        if (dw(site + 0x52) != fail || dw(site + 0x5D) != fail) return null;
        uint cleanup = site + 0x95;
        int co = (int)(cleanup - ImageBase);
        if (!(img[co] == 0x8D && img[co + 1] == 0x4D && img[co + 2] == 0xF0)) return null;
        return new Cnc3ResetSite { Site = site, PpAddr = pp, FailCnt = fail, CleanupVa = cleanup };
    }

    static void PatchCnc3EndScene(uint site)
    {
        // Replace: cmp eax,ebx / je +7 / push eax / call D3D_ERROR
        // With:    test eax,eax / jns +7 (skip pop ecx) / jmp -0x2D (lost-device recovery) / nop x4
        Write(site + 0x5C, new byte[] { 0x85, 0xC0, 0x79, 0x07, 0xEB, 0xD3, 0x90, 0x90, 0x90, 0x90 });
    }

    static void PatchCnc3ResetDevice(Cnc3ResetSite r, uint stubVa)
    {
        uint stub1 = stubVa, stub2 = stubVa + 0x20;
        // Stub 1: clear PP.FullScreen_RefreshRateInHz (offset 0x30) before Device->Reset(pp)
        var s1 = new Asm(stub1);
        s1.E(0xC7, 0x05); s1.D(r.PpAddr + 0x30); s1.D(0);
        s1.E(0x68); s1.D(r.PpAddr);
        s1.E(0x50, 0xFF, 0x51, 0x40, 0xC3);
        Write(stub1, s1.Done(0x20));
        var patch1 = new List<byte> { 0xE8 };
        patch1.AddRange(BitConverter.GetBytes(stub1 - ((r.Site + 0x07) + 5)));
        patch1.AddRange(new byte[] { 0x90, 0x90, 0x90, 0x90 });
        Write(r.Site + 0x07, patch1.ToArray());

        // Stub 2: reset fail counter (ebx == 0), sleep 20 ms, and continue to cleanupVa (never fatal abort at 50)
        IntPtr sleepPtr = GetProcAddress(GetModuleHandle("kernel32.dll"), "Sleep");
        var s2 = new Asm(stub2);
        s2.E(0x89, 0x1D); s2.D(r.FailCnt);
        if (sleepPtr != IntPtr.Zero)
        {
            s2.E(0x6A, 0x14, 0xB8); s2.D(unchecked((uint)sleepPtr.ToInt32())); s2.E(0xFF, 0xD0);
        }
        s2.Rel(0xE9, r.CleanupVa);
        Write(stub2, s2.Done(0x30));
        var patch2 = new List<byte> { 0xE9 };
        patch2.AddRange(BitConverter.GetBytes(stub2 - ((r.Site + 0x50) + 5)));
        patch2.AddRange(new byte[] { 0x90, 0x90, 0x90, 0x90 });
        Write(r.Site + 0x50, patch2.ToArray());
    }

    // tw/kw: the same vehicle sway as ra3
    const string Cnc3SwayPattern = "8B 0D ?? ?? ?? ?? 8B 01 53 FF 50 78 8B D8 39 9E ?? ?? 00 00 74 ?? 8B 8F ?? ?? 00 00 E8 ?? ?? ?? ?? 89 98 ?? ?? 00 00 8B 46 04 8B 40 04 8B 40";

    class Cnc3SwaySite { public uint Guard, Skip, Client, FrameOff, BlockOff, Size, Alloc; public List<uint> Calls = new List<uint>(), AllocSites = new List<uint>(); }

    static Cnc3SwaySite FindCnc3Sway(byte[] img)
    {
        uint m = FindUnique(img, Cnc3SwayPattern);
        if (m == 0) return null;
        int o = (int)(m - ImageBase), end = TextEnd(img);
        var s = new Cnc3SwaySite { Guard = m, Client = BitConverter.ToUInt32(img, o + 2), FrameOff = BitConverter.ToUInt32(img, o + 16), Skip = (uint)(m + 22 + (sbyte)img[o + 21]) };
        // the stub writes the result flag [ebp-1] and reads the info pointer [ebp+8]
        bool flag = false;
        for (int i = o - 0x30; i < o; i++) if (img[i] == 0xC6 && img[i + 1] == 0x45 && img[i + 2] == 0xFF && img[i + 3] == 0x00) flag = true;
        if (!flag || s.Skip - (m + 8) > 127) return null;
        // the case blocks: push [ebp+8] / mov ecx,edi / push esi / call sway function
        for (int i = o + 0x25; i < o + 0xA0; i++)
            if (img[i] == 0xFF && img[i + 1] == 0x75 && img[i + 2] == 0x08 && img[i + 3] == 0x8B && img[i + 4] == 0xCF && img[i + 5] == 0x56 && img[i + 6] == 0xE8) s.Calls.Add(ImageBase + (uint)i + 6);
        if (s.Calls.Count != 4) return null;
        // each starts: cmp [reg+block],0
        uint ctor = 0;
        foreach (uint c in s.Calls)
        {
            int fo = (int)(CallTarget(img, c) - ImageBase), p = -1;
            for (int i = fo; i < fo + 0x20 && p < 0; i++)
                if (img[i] == 0x75 && img[i + 2] == 0x6A && img[i + 4] == 0xE8) p = i + 2;
            if (p < 0) return null;
            uint size = img[p + 1], alloc = CallTarget(img, ImageBase + (uint)p + 2), ct = 0, block = 0;
            for (int i = p + 7; i < p + 24 && ct == 0; i++) if (img[i] == 0xE8) ct = CallTarget(img, ImageBase + (uint)i);
            for (int i = p + 7; i < p + 40 && block == 0; i++) if (img[i] == 0x89 && (img[i + 1] == 0x83 || img[i + 1] == 0x86) && BitConverter.ToUInt32(img, i + 2) < 0x1000) block = BitConverter.ToUInt32(img, i + 2);
            if (ct == 0 || block == 0 || (s.Size != 0 && (size != s.Size || alloc != s.Alloc || ct != ctor || block != s.BlockOff))) return null;
            s.Size = size; s.Alloc = alloc; ctor = ct; s.BlockOff = block;
        }
        // every sway block made anywhere (the four functions + savegame load) gets the bigger size
        int ctorCalls = 0;
        for (int i = 0x1000; i < end - 5; i++)
        {
            if (img[i] != 0xE8 || CallTarget(img, ImageBase + (uint)i) != ctor) continue;
            ctorCalls++;
            for (int j = i - 4; j > i - 24; j--)
                if (img[j] == 0x6A && img[j + 1] == s.Size && img[j + 2] == 0xE8 && CallTarget(img, ImageBase + (uint)j + 2) == s.Alloc) { s.AllocSites.Add(ImageBase + (uint)j + 2); break; }
        }
        return ctorCalls == s.AllocSites.Count && ctorCalls >= 4 ? s : null;
    }

    static void PatchCnc3Sway(byte[] img, Cnc3SwaySite s, uint fpsVa, uint mem)
    {
        Func<uint, byte[]> u = BitConverter.GetBytes;
        uint guardStub = mem, allocStub = mem + 0x60, thunks = mem + 0xA0;   // up to +1A0h
        var g = new Asm(guardStub);
        g.E(0xA1); g.D(fpsVa + FrameRuntime.ArtCeil);
        g.E(0x8B, 0xD8, 0x39, 0x9E); g.D(s.FrameOff); g.J(0x75, "done");             // mov ebx,eax / cmp [esi+frame],ebx / jne done
        g.E(0x8B, 0x87); g.D(s.BlockOff); g.E(0x85, 0xC0); g.J(0x74, "same");        // mov eax,[edi+block] / test / jz same
        g.E(0x8B, 0x4D, 0x08);                                                       // mov ecx,[ebp+8] (info)
        for (byte k = 0; k < 16; k += 4) g.E(0x8B, 0x50, (byte)(s.Size + k), 0x89, 0x51, k);   // mov edx,[eax+size+k] / mov [ecx+k],edx
        g.E(0xC6, 0x45, 0xFF, 0x01);                                                 // mov byte [ebp-1],1
        g.L("same"); g.E(0x3B, 0xDB);                                                // cmp ebx,ebx (ZF=1)
        g.L("done"); g.E(0xC3);
        Write(guardStub, g.Done(0x60));
        // alloc(size) -> alloc(size+16), our 16 bytes start zeroed (the caller cleans its own push)
        var a = new Asm(allocStub);
        a.E(0x68); a.D(s.Size + 16); a.Rel(0xE8, s.Alloc); a.E(0x83, 0xC4, 0x04, 0x85, 0xC0); a.J(0x74, "null");
        for (byte k = 0; k < 16; k += 4) a.E(0xC7, 0x40, (byte)(s.Size + k), 0, 0, 0, 0);
        a.L("null"); a.E(0xC3);
        Write(allocStub, a.Done(0x40));
        // sway function
        var done = new Dictionary<uint, uint>();
        foreach (uint site in s.Calls)
        {
            uint target = CallTarget(img, site), t;
            if (!done.TryGetValue(target, out t))
            {
                t = thunks + (uint)done.Count * 0x40;
                var th = new Asm(t);
                th.E(0x53, 0x8B, 0xD9, 0xFF, 0x74, 0x24, 0x0C, 0xFF, 0x74, 0x24, 0x0C);
                th.Rel(0xE8, target);
                th.E(0x8B, 0x44, 0x24, 0x0C, 0x8B, 0x8B); th.D(s.BlockOff); th.E(0x85, 0xC9); th.J(0x74, "out");
                for (byte k = 0; k < 16; k += 4) th.E(0x8B, 0x50, k, 0x89, 0x51, (byte)(s.Size + k));
                th.L("out"); th.E(0x5B, 0xC2, 0x08, 0x00);
                Write(t, th.Done(0x40));
                done[target] = t;
            }
            Write(site + 1, u(t - (site + 5)));
        }
        foreach (uint site in s.AllocSites) Write(site + 1, u(allocStub - (site + 5)));
        // guard: push ebx / call stub / je skip / nop x14 (22 bytes)
        var p = new List<byte> { 0x53, 0xE8 }; p.AddRange(u(guardStub - (s.Guard + 6)));
        p.Add(0x74); p.Add((byte)(s.Skip - (s.Guard + 8)));
        while (p.Count < 22) p.Add(0x90);
        Write(s.Guard, p.ToArray());
    }


    // end of .text (img is mapped, see MapImage)
    static int TextEnd(byte[] img)
    {
        int pe = BitConverter.ToInt32(img, 0x3C);
        int sec = pe + 24 + BitConverter.ToUInt16(img, pe + 20);
        return (int)(BitConverter.ToUInt32(img, sec + 12) + BitConverter.ToUInt32(img, sec + 16));
    }

    // exe file -> memory layout
    internal static byte[] MapImage(byte[] file)
    {
        int pe = BitConverter.ToInt32(file, 0x3C), n = BitConverter.ToUInt16(file, pe + 6), opt = pe + 24;
        int secs = opt + BitConverter.ToUInt16(file, pe + 20);
        var img = new byte[Math.Max(BitConverter.ToInt32(file, opt + 56), file.Length)];
        Array.Copy(file, img, BitConverter.ToInt32(file, opt + 60));   // headers
        for (int i = 0; i < n; i++)
        {
            int s = secs + i * 40;
            int va = BitConverter.ToInt32(file, s + 12), raw = BitConverter.ToInt32(file, s + 20), size = BitConverter.ToInt32(file, s + 16);
            size = Math.Min(size, Math.Min(file.Length - raw, img.Length - va));
            if (size > 0) Array.Copy(file, raw, img, va, size);
        }
        return img;
    }

    // particle manager update
    static readonly int[] ParticleUpdateSig = {
        0x83, 0xEC, 0x08, 0x53, 0x55, 0x56, 0x57, 0x8B, 0xF9, 0x89, 0x7C, 0x24, 0x14,
        0xE8, -1, -1, -1, -1, 0xC7, 0x87, 0x84, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };

    static uint FindParticleSim(byte[] img, out uint sim)
    {
        var hits = Scan(img, ParticleUpdateSig);
        sim = 0;
        if (hits.Count != 1) return 0;
        uint site = ImageBase + (uint)hits[0] + 13;
        sim = site + 5 + BitConverter.ToUInt32(img, hits[0] + 14);
        return site;
    }

    // A discrete update runs on the first draw in each 30 Hz interval.
    // Each subsystem tracks its own last interval, including across pauses.
    static byte[] VisualGate(uint stubVa, uint fn, uint last, uint step)
    {
        var s = new Asm(stubVa);
        s.E(0xA1); s.D(step); s.E(0x3B, 0x05); s.D(last); s.J(0x74, "skip");
        s.E(0xA3); s.D(last); s.Rel(0xE9, fn);
        s.L("skip"); s.E(0x33, 0xC0, 0xC3);
        return s.Done(0x40);
    }

    static void ThrottleParticles(uint site, uint sim, uint fpsVa, uint accVa, uint stubVa)
    {
        Write(stubVa, VisualGate(stubVa, sim, accVa, fpsVa + FrameRuntime.ArtFrame));
        var call = new List<byte> { 0xE8 };
        call.AddRange(BitConverter.GetBytes(stubVa - (site + 5)));
        Write(site, call.ToArray());
    }

    static List<int> Scan(byte[] d, int[] pat)
    {
        var r = new List<int>();
        int end = Math.Min(d.Length, 0x7E0000) - pat.Length; // .text only
        for (int i = 0x1000; i <= end; i++)
        {
            if (d[i] != pat[0]) continue;
            int j = 1;
            while (j < pat.Length && (pat[j] < 0 || d[i + j] == pat[j])) j++;
            if (j == pat.Length) r.Add(i);
        }
        return r;
    }

    // ---- win32 ----

    const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, PAGE_EXECUTE_READWRITE = 0x40;

    // memory helpers
    static IntPtr Alloc(int size)
    {
        return VirtualAlloc(IntPtr.Zero, (UIntPtr)size, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
    }
    static bool Protect(IntPtr addr, UIntPtr size, uint prot, out uint old)
    {
        return VirtualProtect(addr, size, prot, out old);
    }
    static void FlushCode() { FlushInstructionCache(GetCurrentProcess(), IntPtr.Zero, UIntPtr.Zero); }
    static byte[] Read(uint va, int n)
    {
        var b = new byte[n];
        Marshal.Copy((IntPtr)va, b, 0, n);
        return b;
    }
    // patch memory bookkeeping
    static uint patchMem, patchMemSize;
    static List<Tuple<uint, int>> memWrites = new List<Tuple<uint, int>>();
    static List<string> memOverlaps = new List<string>();
    static void TrackWrite(uint va, int n)
    {
        if (patchMem == 0 || va < patchMem || va >= patchMem + patchMemSize) return;
        if (va + n > patchMem + patchMemSize) memOverlaps.Add(string.Format("+{0:X}..+{1:X} runs past the end", va - patchMem, va + n - patchMem));
        foreach (var w in memWrites)
            if (va < w.Item1 + w.Item2 && w.Item1 < va + n && !(w.Item1 == va && w.Item2 == n))
                memOverlaps.Add(string.Format("+{0:X}..+{1:X} over +{2:X}..+{3:X}", va - patchMem, va + n - patchMem, w.Item1 - patchMem, w.Item1 + w.Item2 - patchMem));
        memWrites.Add(Tuple.Create(va, n));
    }

    // Build the title's entire timing plan before altering game code.
    // This list only exists in the verified game at startup. Scratch data
    // is private until its first reference is committed.
    static readonly List<Tuple<uint, byte[]>> gameTiming = new List<Tuple<uint, byte[]>>();

    static void Write(uint va, byte[] data)
    {
        if (va >= patchMem && va - patchMem < patchMemSize)
        {
            if (data.Length > patchMemSize - (va - patchMem))
                throw new InvalidOperationException("Timing data exceeds its allocated space.");
            TrackWrite(va, data.Length);
            Marshal.Copy(data, 0, (IntPtr)va, data.Length);
            return;
        }
        gameTiming.Add(Tuple.Create(va, data));
    }

    static void CommitGameTiming(byte[] img)
    {
        // Even the correct Steam version may already have another mod
        // installed. Check all affected bytes before committing any edits.
        foreach (var change in gameTiming)
        {
            uint va = change.Item1;
            int n = change.Item2.Length;
            if (va < ImageBase || va - ImageBase > img.Length - n)
                throw new InvalidOperationException("Timing site outside the game image.");
            byte[] current = Read(va, n);
            for (int i = 0; i < n; ++i)
                if (current[i] != img[(int)(va - ImageBase) + i])
                    throw new InvalidOperationException("Game timing modified at 0x" + va.ToString("X") + ". Check for other mods.");
        }
        int done = 0;
        try
        {
            foreach (var change in gameTiming)
            {
                SetGameTiming(change.Item1, change.Item2, 0, change.Item2.Length);
                ++done;
            }
        }
        catch
        {
            while (done > 0)
            {
                var change = gameTiming[--done];
                SetGameTiming(change.Item1, img, (int)(change.Item1 - ImageBase), change.Item2.Length);
            }
            throw;
        }
        finally
        {
            gameTiming.Clear();
            FlushCode();
        }
    }

    static void SetGameTiming(uint va, byte[] source, int offset, int count)
    {
        uint old;
        if (!Protect((IntPtr)va, (UIntPtr)count, PAGE_EXECUTE_READWRITE, out old))
            throw new InvalidOperationException("Could not apply timing at 0x" + va.ToString("X"));
        try { Marshal.Copy(source, offset, (IntPtr)va, count); }
        finally { Protect((IntPtr)va, (UIntPtr)count, old, out old); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool VirtualProtect(IntPtr addr, UIntPtr size, uint protect, out uint old);

    [DllImport("kernel32.dll")] static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, UIntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string proc);
}

// particle vertex shader edit

static class PfxShader
{
    const int ADD = 2, MUL = 5, RCP = 6, MIN = 10, SLT = 12, DEF = 0x51, COMMENT = 0xFFFE, END = 0xFFFF;
    const int TEMP = 0, INPUT = 1, CONST = 2;

    static int RegType(uint p) { return (int)(((p >> 28) & 7) | ((p >> 8) & 0x18)); }
    static int RegNum(uint p) { return (int)(p & 0x7FF); }
    static int Swz(uint p) { return (int)((p >> 16) & 0xFF); }
    static int SrcMod(uint p) { return (int)((p >> 24) & 0xF); }
    static int Mask(uint p) { return (int)((p >> 16) & 0xF); }
    static bool Rel(uint p) { return (p & 0x2000) != 0; }
    static int Rep(int c) { return c | c << 2 | c << 4 | c << 6; }
    // single component of a replicated swizzle (.x .y .z .w), -1 otherwise
    static int SwzComp(uint p) { int s = Swz(p), c = s & 3; return s == Rep(c) ? c : -1; }
    static int MaskComp(uint p) { int m = Mask(p); for (int c = 0; c < 4; c++) if (m == 1 << c) return c; return -1; }
    static uint Reg(int type, int num) { return 0x80000000u | (uint)(type & 7) << 28 | (uint)(type & 0x18) << 8 | (uint)num; }
    static uint Dst(int type, int num, int comp) { return Reg(type, num) | 1u << (16 + comp); }
    static uint Src(int type, int num, int comp, bool neg) { return Reg(type, num) | (uint)Rep(comp) << 16 | (neg ? 1u << 24 : 0); }
    static uint Op(int op, int len) { return (uint)op | (uint)len << 24; }
    static bool Is(uint p, int type, int num, int comp) { return !Rel(p) && RegType(p) == type && RegNum(p) == num && SwzComp(p) == comp; }

    class Ins { public int At, Op, Len; }

    // null: not a particle shader of the known shape, leave it alone
    public static uint[] Edit(uint[] t, float slack, out string why)
    {
        why = "";
        if (t.Length < 2 || (t[0] != 0xFFFE0300 && t[0] != 0xFFFE0200 && t[0] != 0xFFFE0201)) { why = "not vs_2_0 / vs_3_0"; return null; }   // same tokens and instructions in all three
        var ins = new List<Ins>();
        int maxConst = -1;
        for (int i = 1; i < t.Length;)
        {
            int op = (int)(t[i] & 0xFFFF);
            if (op == END) break;
            if (op == COMMENT) { i += 1 + (int)((t[i] >> 16) & 0x7FFF); continue; }
            int len = (int)((t[i] >> 24) & 0xF);
            ins.Add(new Ins { At = i, Op = op, Len = len });
            for (int k = 1; k <= len && i + k < t.Length; k++)
                if ((t[i + k] & 0x80000000) != 0 && RegType(t[i + k]) == CONST) maxConst = Math.Max(maxConst, RegNum(t[i + k]));
            i += 1 + len;
        }
        // age: add rA.a, cT.x, -v1.w (either order)
        Ins age = null; int ageReg = -1, ageComp = -1;
        foreach (var n in ins)
        {
            if (n.Op != ADD || n.Len != 3) continue;
            uint d = t[n.At + 1], s0 = t[n.At + 2], s1 = t[n.At + 3];
            uint v = Is(s0, INPUT, 1, 3) ? s0 : Is(s1, INPUT, 1, 3) ? s1 : 0, c = v == s0 ? s1 : s0;
            if (v == 0 || SrcMod(v) != 1 || RegType(c) != CONST || SrcMod(c) != 0 || Rel(c) || RegType(d) != TEMP || MaskComp(d) < 0) continue;
            if (age != null) { why = "two age instructions"; return null; }
            age = n; ageReg = RegNum(d); ageComp = MaskComp(d);
        }
        if (age == null) { why = "no age"; return null; }
        // expired: slt rB.b, v0.w, rA.a
        Ins slt = null; Ins rcp = null; Ins mul = null; int rcpReg = -1, rcpComp = -1;
        foreach (var n in ins)
        {
            if (n.At <= age.At) continue;
            if (n.Op == SLT && n.Len == 3 && slt == null && Is(t[n.At + 2], INPUT, 0, 3) && SrcMod(t[n.At + 2]) == 0 && Is(t[n.At + 3], TEMP, ageReg, ageComp) && SrcMod(t[n.At + 3]) == 0 && MaskComp(t[n.At + 1]) >= 0 && RegType(t[n.At + 1]) == TEMP)
                slt = n;
            else if (n.Op == RCP && n.Len == 2 && rcp == null && Is(t[n.At + 2], INPUT, 0, 3) && SrcMod(t[n.At + 2]) == 0 && RegType(t[n.At + 1]) == TEMP && MaskComp(t[n.At + 1]) >= 0)
            { rcp = n; rcpReg = RegNum(t[n.At + 1]); rcpComp = MaskComp(t[n.At + 1]); }
            else if (n.Op == MUL && n.Len == 3 && rcp != null && mul == null && RegType(t[n.At + 1]) == TEMP && MaskComp(t[n.At + 1]) >= 0 &&
                ((Is(t[n.At + 2], TEMP, ageReg, ageComp) && Is(t[n.At + 3], TEMP, rcpReg, rcpComp)) || (Is(t[n.At + 3], TEMP, ageReg, ageComp) && Is(t[n.At + 2], TEMP, rcpReg, rcpComp))) &&
                SrcMod(t[n.At + 2]) == 0 && SrcMod(t[n.At + 3]) == 0)
                mul = n;
        }
        // no slt: shaders without the expiry test
        if (rcp == null || mul == null) { why = "shape: rcp " + (rcp != null) + " mul " + (mul != null); return null; }
        if (maxConst >= 250) { why = "constant c" + maxConst + " in use"; return null; }
        const int K = 255;
        int sltAt = slt != null ? slt.At : -1, sltReg = slt != null ? RegNum(t[slt.At + 1]) : 0, sltComp = slt != null ? MaskComp(t[slt.At + 1]) : 0;
        int mulReg = RegNum(t[mul.At + 1]), mulComp = MaskComp(t[mul.At + 1]);
        var o = new List<uint> { t[0] };
        // def c255, slack, 1, 0, 0
        o.Add(Op(DEF, 5)); o.Add(Reg(CONST, K) | 0xFu << 16);
        o.Add(BitConverter.ToUInt32(BitConverter.GetBytes(slack), 0)); o.Add(BitConverter.ToUInt32(BitConverter.GetBytes(1f), 0)); o.Add(0); o.Add(0);
        for (int i = 1; i < t.Length; i++)
        {
            if (i == sltAt)
            {
                // add rB.b, rA.a, -c255.x / slt rB.b, v0.w, rB.b
                o.Add(Op(ADD, 3)); o.Add(Dst(TEMP, sltReg, sltComp)); o.Add(Src(TEMP, ageReg, ageComp, false)); o.Add(Src(CONST, K, 0, true));
                o.Add(t[i]); o.Add(t[i + 1]); o.Add(t[i + 2]); o.Add(Src(TEMP, sltReg, sltComp, false));
                i += 3; continue;
            }
            o.Add(t[i]);
            if (i == mul.At)
            {
                for (int k = 1; k <= mul.Len; k++) o.Add(t[i + k]);
                // min rN.n, rN.n, c255.y
                o.Add(Op(MIN, 3)); o.Add(Dst(TEMP, mulReg, mulComp)); o.Add(Src(TEMP, mulReg, mulComp, false)); o.Add(Src(CONST, K, 1, false));
                i += mul.Len;
            }
        }
        return o.ToArray();
    }
}


// the particle shader edit needs the shaders as the game creates them
static class D3DHook
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Create9Fn(uint sdk);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateDeviceFn(IntPtr self, uint adapter, uint type, IntPtr wnd, uint flags, IntPtr pp, IntPtr ppDev);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateVSFn(IntPtr self, IntPtr func, IntPtr ppShader);
    // kept in statics so the GC never collects a delegate the game still calls
    static Create9Fn origCreate9, hookCreate9;
    static CreateDeviceFn origCreateDevice, hookCreateDevice;
    static CreateVSFn origCreateVS, hookCreateVS;
    static IntPtr hookDevicePtr, hookVSPtr;
    static float slack;
    static int edited, refused, seenCreate9, seenDevice, seenVS;
    static IntPtr iatSlot, devSlot, codeHook;
    static string lastError = "";

    // null = hooked, else why not
    public static string Install(string dir, float pfxSlack)
    {
        slack = pfxSlack;
        IntPtr slot = FindImport("d3d9.dll", "Direct3DCreate9");
        if (slot == IntPtr.Zero) return "no Direct3DCreate9 import";
        iatSlot = slot;
        origCreate9 = (Create9Fn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(slot), typeof(Create9Fn));
        hookCreate9 = Create9Hook; hookCreateDevice = CreateDeviceHook; hookCreateVS = CreateVSHook;
        hookDevicePtr = Marshal.GetFunctionPointerForDelegate(hookCreateDevice);
        hookVSPtr = Marshal.GetFunctionPointerForDelegate(hookCreateVS);
        WritePtr(slot, Marshal.GetFunctionPointerForDelegate(hookCreate9));
        // one line after a minute
        IntPtr mine9 = Marshal.ReadIntPtr(slot);
        new Thread(() =>
        {
            Thread.Sleep(60000);
            string s = "particle shaders: vertex shaders " + seenVS + ", edited " + edited + (refused > 0 ? ", refused " + refused : "");
            try { if (Marshal.ReadIntPtr(iatSlot) != mine9) s += ", import hook replaced"; if (codeHook == IntPtr.Zero) s += ", no code hook"; else if (Marshal.ReadByte(codeHook) != 0xE9) s += ", code hook replaced"; } catch { }
            Log(dir, s + (lastError != "" ? ", error: " + lastError : ""));
        }) { IsBackground = true }.Start();
        return null;
    }

    static void Log(string dir, string s) { try { File.AppendAllText(Path.Combine(dir, Game.Log), s + "\r\n"); } catch { } }

    static IntPtr Create9Hook(uint sdk)
    {
        IntPtr d3d = origCreate9(sdk);
        Interlocked.Increment(ref seenCreate9);
        try
        {
            if (d3d != IntPtr.Zero)
            {
                IntPtr s = Marshal.ReadIntPtr(d3d) + 16 * 4, cur = Marshal.ReadIntPtr(s);
                if (cur != hookDevicePtr && origCreateDevice == null)
                {
                    origCreateDevice = (CreateDeviceFn)Marshal.GetDelegateForFunctionPointer(cur, typeof(CreateDeviceFn));
                    WritePtr(s, hookDevicePtr);
                }
            }
        }
        catch (Exception x) { lastError = "create9: " + x.Message; }
        return d3d;
    }

    static int CreateDeviceHook(IntPtr self, uint adapter, uint type, IntPtr wnd, uint flags, IntPtr pp, IntPtr ppDev)
    {
        int hr = origCreateDevice(self, adapter, type, wnd, flags, pp, ppDev);
        Interlocked.Increment(ref seenDevice);
        try
        {
            if (hr >= 0 && ppDev != IntPtr.Zero && Marshal.ReadIntPtr(ppDev) != IntPtr.Zero)
            {
                IntPtr s = Marshal.ReadIntPtr(Marshal.ReadIntPtr(ppDev)) + 91 * 4, cur = Marshal.ReadIntPtr(s);
                if (cur != hookVSPtr && origCreateVS == null)
                {
                    // the device's vtable is a per-device copy that d3d9 rewrites later
                    var b = new byte[7]; Marshal.Copy(cur, b, 0, 7);
                    IntPtr tramp = b[0] == 0x6A && b[2] == 0xB8 ? VirtualAlloc(IntPtr.Zero, (UIntPtr)16, 0x3000, 0x40) : IntPtr.Zero;
                    if (tramp != IntPtr.Zero)
                    {
                        var t = new byte[12]; Array.Copy(b, t, 7);
                        t[7] = 0xE9; Array.Copy(BitConverter.GetBytes((int)((long)cur + 7 - ((long)tramp + 12))), 0, t, 8, 4);
                        Marshal.Copy(t, 0, tramp, 12);
                        origCreateVS = (CreateVSFn)Marshal.GetDelegateForFunctionPointer(tramp, typeof(CreateVSFn));
                        var j = new byte[7]; j[0] = 0xE9; Array.Copy(BitConverter.GetBytes((int)((long)hookVSPtr - ((long)cur + 5))), 0, j, 1, 4); j[5] = 0x90; j[6] = 0x90;
                        uint old;
                        if (!VirtualProtect(cur, (UIntPtr)7, 0x40, out old)) throw new Exception("couldn't unprotect CreateVertexShader");
                        Marshal.Copy(j, 0, cur, 7);
                        VirtualProtect(cur, (UIntPtr)7, old, out old);
                        FlushInstructionCache(GetCurrentProcess(), cur, (UIntPtr)7);
                        codeHook = cur;
                    }
                    else
                    {
                        origCreateVS = (CreateVSFn)Marshal.GetDelegateForFunctionPointer(cur, typeof(CreateVSFn));
                        WritePtr(s, hookVSPtr);
                        devSlot = s;
                    }
                }
            }
        }
        catch (Exception x) { lastError = "device: " + x.Message; }
        return hr;
    }

    static int CreateVSHook(IntPtr self, IntPtr func, IntPtr ppShader)
    {
        uint[] e = null;
        Interlocked.Increment(ref seenVS);
        try
        {
            uint[] t = ReadShader(func);
            string why;
            if (t != null) e = PfxShader.Edit(t, slack, out why);
        }
        catch (Exception x) { e = null; lastError = "shader: " + x.Message; }
        if (e != null)
        {
            var h = GCHandle.Alloc(e, GCHandleType.Pinned);
            try
            {
                int hr = origCreateVS(self, h.AddrOfPinnedObject(), ppShader);
                if (hr >= 0) { Interlocked.Increment(ref edited); return hr; }
                Interlocked.Increment(ref refused);
            }
            finally { h.Free(); }
        }
        return origCreateVS(self, func, ppShader);
    }

    // a vertex shader's tokens up to and including the end token
    static uint[] ReadShader(IntPtr f)
    {
        if (f == IntPtr.Zero) return null;
        uint v = (uint)Marshal.ReadInt32(f);
        if (v != 0xFFFE0300 && v != 0xFFFE0200 && v != 0xFFFE0201) return null;
        int i = 1;
        while (i < 0x10000)
        {
            uint tok = (uint)Marshal.ReadInt32(f, i * 4);
            if (tok == 0x0000FFFF) { i++; break; }
            i += 1 + (int)((tok & 0xFFFF) == 0xFFFE ? (tok >> 16) & 0x7FFF : (tok >> 24) & 0xF);
        }
        if (i >= 0x10000) return null;
        var t = new uint[i];
        for (int k = 0; k < i; k++) t[k] = (uint)Marshal.ReadInt32(f, k * 4);
        return t;
    }

    // the exe's import address table slot for dll!fn (the game itself, not a dll)
    static IntPtr FindImport(string dll, string fn)
    {
        IntPtr b = Process.GetCurrentProcess().MainModule.BaseAddress;
        int pe = Marshal.ReadInt32(b, 0x3C), imp = Marshal.ReadInt32(b, pe + 0x80);
        if (imp == 0) return IntPtr.Zero;
        for (int d = imp; Marshal.ReadInt32(b, d + 12) != 0; d += 20)
        {
            if (!string.Equals(Marshal.PtrToStringAnsi(b + Marshal.ReadInt32(b, d + 12)), dll, StringComparison.OrdinalIgnoreCase)) continue;
            int names = Marshal.ReadInt32(b, d), iat = Marshal.ReadInt32(b, d + 16);
            if (names == 0) names = iat;
            for (int k = 0; ; k++)
            {
                int e = Marshal.ReadInt32(b, names + k * 4);
                if (e == 0) break;
                if (e < 0) continue;   // by ordinal
                if (Marshal.PtrToStringAnsi(b + e + 2) == fn) return b + iat + k * 4;
            }
        }
        return IntPtr.Zero;
    }

    static void WritePtr(IntPtr at, IntPtr v)
    {
        uint old;
        if (!VirtualProtect(at, (UIntPtr)4, 0x04, out old)) throw new Exception("couldn't unprotect 0x" + at.ToString("X"));
        Marshal.WriteIntPtr(at, v);
        VirtualProtect(at, (UIntPtr)4, old, out old);
    }

    [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, UIntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string proc);
    [DllImport("kernel32.dll")] static extern bool VirtualProtect(IntPtr addr, UIntPtr size, uint protect, out uint old);
}

namespace SageFramePacer
{
    public static class DllEntry
    {
        public static int Run(string dir) { return Program.InProcess(dir); }
    }
}
