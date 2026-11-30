using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

class Program
{
    // The game's NGUI UI was authored for an iPhone-5 canvas (640x1136, 16:9).
    // We scale by WIDTH instead of height so the canvas always fits, plus ~3%
    // safety margin because a few widgets sit flush against the design edge.
    const int DesignWidth = 660;

    // Top safe-area inset (screen pixels) so top-anchored UI clears the camera
    // punch-hole band (104px) and the panel's rounded corner arcs (radius 108).
    const float TopInset = 100f;

    static IEnumerable<TypeDefinition> AllTypes(TypeDefinition t)
    {
        yield return t;
        foreach (var n in t.NestedTypes.SelectMany(AllTypes)) yield return n;
    }

    static string DumpIl(MethodDefinition m)
    {
        var sb = new System.Text.StringBuilder();
        if (!m.HasBody) return "<no body>";
        foreach (var i in m.Body.Instructions) sb.AppendLine("  " + i.OpCode + " " + i.Operand);
        return sb.ToString();
    }

    static void PatchUIRoot(ModuleDefinition mod, List<TypeDefinition> types)
    {
        var root = types.First(t => t.Name == "UIRoot");
        var update = root.Methods.First(m => m.Name == "Update");
        var il = update.Body.GetILProcessor();
        var insns = update.Body.Instructions;

        Console.WriteLine("=== BEFORE UIRoot.Update (manualHeight block) ===");

        int startIdx = -1;
        for (int i = 0; i < insns.Count; i++)
            if (insns[i].OpCode == OpCodes.Ldc_I4_2) { startIdx = i; break; }
        if (startIdx < 0) throw new Exception("UIRoot: ldc.i4.2 anchor not found");

        int endIdx = -1;
        for (int i = startIdx; i < insns.Count; i++)
            if (insns[i].Operand is MethodReference mr && mr.Name == "Max" &&
                mr.DeclaringType != null && mr.DeclaringType.Name == "Mathf") { endIdx = i; break; }
        if (endIdx < 0) throw new Exception("UIRoot: Mathf.Max anchor not found");

        var after = insns[endIdx + 1];
        if (!(after.Operand is FieldReference fr0) || fr0.Name != "manualHeight")
            throw new Exception("UIRoot: unexpected instruction after anchor: " + after);

        var unityAsm = mod.AssemblyResolver.Resolve(mod.AssemblyReferences.First(r => r.Name == "UnityEngine"));
        var screenType = unityAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Screen");
        var mathfType = unityAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Mathf");
        var screenH = mod.ImportReference(screenType.Properties.First(p => p.Name == "height").GetMethod);
        var screenW = mod.ImportReference(screenType.Properties.First(p => p.Name == "width").GetMethod);
        var maxInt = mod.ImportReference(mathfType.Methods.First(m =>
            m.Name == "Max" && m.Parameters.Count == 2 &&
            m.Parameters[0].ParameterType.MetadataType == MetadataType.Int32));

        var block = new List<Instruction>();
        for (int i = startIdx; i <= endIdx; i++) block.Add(insns[i]);
        var replacement = new List<Instruction>
        {
            il.Create(OpCodes.Ldc_I4, DesignWidth),
            il.Create(OpCodes.Call, screenH),
            il.Create(OpCodes.Mul),
            il.Create(OpCodes.Ldc_I4_1),
            il.Create(OpCodes.Call, screenW),
            il.Create(OpCodes.Call, maxInt),
            il.Create(OpCodes.Div),
        };
        foreach (var ins in replacement) il.InsertBefore(after, ins);
        foreach (var ins in block) il.Remove(ins);
        Console.WriteLine("   patched: manualHeight = " + DesignWidth + " * Screen.height / max(1, Screen.width)");
    }

    static void PatchUIAnchor(List<TypeDefinition> types)
    {
        var anchor = types.First(t => t.Name == "UIAnchor");
        var update = anchor.Methods.First(m => m.Name == "Update");
        var il = update.Body.GetILProcessor();
        var insns = update.Body.Instructions.ToList();

        int hits = 0;
        for (int i = 0; i + 1 < insns.Count; i++)
        {
            if (!(insns[i].Operand is MethodReference mr)) continue;
            if (mr.DeclaringType == null || mr.DeclaringType.Name != "Rect") continue;
            if (mr.Name != "get_yMax") continue;
            if (insns[i + 1].OpCode != OpCodes.Stfld) continue;
            if (!(insns[i + 1].Operand is FieldReference f) || f.Name != "y") continue;

            // pos.y = rect.yMax - TopInset
            var target = insns[i + 1];
            il.InsertBefore(target, il.Create(OpCodes.Ldc_R4, TopInset));
            il.InsertBefore(target, il.Create(OpCodes.Sub));
            hits++;
        }
        Console.WriteLine("=== UIAnchor.Update: top-anchor insets inserted: " + hits);
        if (hits != 1) throw new Exception("UIAnchor: expected exactly 1 top-anchor site, found " + hits);
    }

    // ---------------------------------------------------------------------
    // "Lands of Oz" enable/disable
    //   PlayerPrefs flag "trz_lands_enabled" (0 = disabled, the default).
    //   disabled -> LocallyAvailableCount() reports 1, which makes
    //     * TrackBuilder.ChooseNextTrackPiece skip spawning transition junctions
    //     * TransitionSignDecider.chooseDestination return without a destination
    //     so the run can never move to Winkie Country / Dark Forest / Emerald City.
    // ---------------------------------------------------------------------
    const string LandsKey = "trz_lands_enabled";

    static MethodReference ImportPlayerPrefs(ModuleDefinition mod, string name, Type[] parms)
    {
        var unityAsm = mod.AssemblyResolver.Resolve(mod.AssemblyReferences.First(r => r.Name == "UnityEngine"));
        var pp = unityAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.PlayerPrefs");
        var m = pp.Methods.First(x => x.Name == name && x.Parameters.Count == parms.Length &&
                                     x.Parameters.Select(p => p.ParameterType.MetadataType)
                                      .SequenceEqual(parms.Select(t => Type.GetTypeCode(t) == TypeCode.Int32 ? MetadataType.Int32 : MetadataType.String)));
        return mod.ImportReference(m);
    }

    static void PatchLands(ModuleDefinition mod, List<TypeDefinition> types)
    {
        var getInt = ImportPlayerPrefs(mod, "GetInt", new[] { typeof(string), typeof(int) });
        var setInt = ImportPlayerPrefs(mod, "SetInt", new[] { typeof(string), typeof(int) });

        // (a) EnvironmentSetManager.LocallyAvailableCount()
        var esm = types.First(t => t.Name == "EnvironmentSetManager");
        var lac = esm.Methods.First(m => m.Name == "LocallyAvailableCount");
        var oldIns = lac.Body.Instructions.ToList();
        var localDictField = oldIns.OfType<Instruction>().Select(i => i.Operand).OfType<FieldReference>()
                                   .First(f => f.Name == "LocalDict");
        var getCount = oldIns.Select(i => i.Operand).OfType<MethodReference>().First(m => m.Name == "get_Count");
        lac.Body.Instructions.Clear();
        lac.Body.Variables.Clear();
        var il = lac.Body.GetILProcessor();
        var retOne = il.Create(OpCodes.Ldc_I4_1);
        il.Append(il.Create(OpCodes.Ldstr, LandsKey));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Call, getInt));
        il.Append(il.Create(OpCodes.Brfalse, retOne));
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Ldfld, localDictField));
        il.Append(il.Create(OpCodes.Callvirt, getCount));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(retOne);
        il.Append(il.Create(OpCodes.Ret));
        Console.WriteLine("=== LocallyAvailableCount patched ===");
        Console.WriteLine(DumpIl(lac));

        // (b) UIWorldOfOzList.RefreshData(): installed flag for the "Lands of Oz" cell.
        //     NOTE: the original body starts with
        //        if (!UIManagerOz.SharedInstance.deviceSupportsHiRes) return;
        //     so on this device the whole method (and therefore the cell state) is skipped.
        //     Drop that guard by turning the "brfalse" into "pop" so the flags are always
        //     recomputed.
        var list = types.First(t => t.Name == "UIWorldOfOzList");
        var refreshData = list.Methods.First(m => m.Name == "RefreshData");
        var ri = refreshData.Body.GetILProcessor();
        var insR = refreshData.Body.Instructions;
        bool guardDropped = false;
        for (int i = 0; i + 1 < insR.Count; i++)
        {
            if (insR[i].OpCode == OpCodes.Ldfld && insR[i].Operand is FieldReference frHi &&
                frHi.Name == "deviceSupportsHiRes" && insR[i + 1].OpCode == OpCodes.Brfalse)
            {
                ri.Replace(insR[i + 1], ri.Create(OpCodes.Pop));
                guardDropped = true;
                break;
            }
        }
        Console.WriteLine("=== RefreshData: deviceSupportsHiRes guard dropped: " + guardDropped);

        // Keep the unrelated "HD Assets" row looking exactly as it does today: with the
        // guard gone its `installed` flag would now be recomputed as !NeedHiresUI(),
        // which can flip it to INSTALL. Pin it to installed=true instead.
        var needHires = refreshData.Body.Instructions.First(i => i.Operand is MethodReference mrH &&
                                                                 mrH.Name == "NeedHiresUI");
        ri.Replace(needHires, ri.Create(OpCodes.Ldc_I4_0));
        Console.WriteLine("=== RefreshData: HD Assets row pinned to installed=true ===");
        var target = refreshData.Body.Instructions.First(i => i.Operand is MethodReference mr &&
                                                             mr.Name == "HaveAllLocationsBeenDownloaded");
        ri.InsertBefore(target, ri.Create(OpCodes.Ldstr, LandsKey));
        ri.InsertBefore(target, ri.Create(OpCodes.Ldc_I4_0));
        ri.InsertBefore(target, ri.Create(OpCodes.Call, getInt));
        ri.InsertBefore(target, ri.Create(OpCodes.Ldc_I4_0));
        ri.InsertBefore(target, ri.Create(OpCodes.Cgt_Un));
        ri.Remove(target);
        Console.WriteLine("=== RefreshData patched (installed = pref != 0) ===");

        // (c) UIWorldOfOzList.CellButtonPressed(): the cell button toggles instead of downloading.
        //     The original code identifies the cell by walking up 3 transforms and comparing the
        //     name to "cell0"/"cell1". That lookup is fragile, so drop the "cell1" comparison:
        //     anything that is not "cell0" (the HD-Assets row) is the Lands row.
        var cellPressed = list.Methods.First(m => m.Name == "CellButtonPressed");
        var ci = cellPressed.Body.GetILProcessor();
        // There are TWO StartDownloadPrompts calls: the first is the "cell0"/HD-Assets
        // branch, the second is the "cell1"/Lands-of-Oz branch. Patch only the second.
        var dlCalls = cellPressed.Body.Instructions
            .Where(i => i.Operand is MethodReference mr2 && mr2.Name == "StartDownloadPrompts")
            .ToList();
        if (dlCalls.Count != 2) throw new Exception("CellButtonPressed: expected 2 StartDownloadPrompts calls, got " + dlCalls.Count);
        var startDl = dlCalls[1];
        for (int i = 0; i < 5; i++) ci.InsertBefore(startDl, ci.Create(OpCodes.Pop));
        ci.InsertBefore(startDl, ci.Create(OpCodes.Ldstr, LandsKey));
        ci.InsertBefore(startDl, ci.Create(OpCodes.Ldstr, LandsKey));
        ci.InsertBefore(startDl, ci.Create(OpCodes.Ldc_I4_0));
        ci.InsertBefore(startDl, ci.Create(OpCodes.Call, getInt));
        ci.InsertBefore(startDl, ci.Create(OpCodes.Ldc_I4_0));
        ci.InsertBefore(startDl, ci.Create(OpCodes.Ceq));
        ci.InsertBefore(startDl, ci.Create(OpCodes.Call, setInt));
        ci.Remove(startDl);

        var unityForDebug = mod.AssemblyResolver.Resolve(mod.AssemblyReferences.First(r => r.Name == "UnityEngine"));
        var debugLog = mod.ImportReference(
            unityForDebug.MainModule.Types.First(t => t.FullName == "UnityEngine.Debug")
                .Methods.First(x => x.Name == "Log" && x.Parameters.Count == 1));

        var insC = cellPressed.Body.Instructions;
        int cell1Idx = -1;
        for (int i = 0; i + 2 < insC.Count; i++)
            if (insC[i].OpCode == OpCodes.Ldstr && (string)insC[i].Operand == "cell1" &&
                insC[i + 1].Operand is MethodReference eq && eq.Name == "op_Equality")
            { cell1Idx = i; break; }
        if (cell1Idx < 0) throw new Exception("CellButtonPressed: 'cell1' comparison not found");

        var keep = insC[cell1Idx];           // the computed cell name (unused now)
        var eqIns = insC[cell1Idx + 1];
        var brIns = insC[cell1Idx + 2];
        // [name] -> pop  (drop the "cell1" comparison, always fall into the toggle)
        ci.InsertBefore(keep, ci.Create(OpCodes.Pop));
        ci.Remove(keep);
        ci.Remove(eqIns);
        ci.Remove(brIns);
        Console.WriteLine("=== CellButtonPressed patched (toggles for any non-cell0 button, logs cell name) ===");

        // (d) The WorldOfOzCellOz prefab wires its button to "OnWorldOfOzCellPressed",
        //     a handler that does not exist in this build (SendMessage uses
        //     DontRequireReceiver, so it fails silently). Create it.
        var gameObjectType = mod.ImportReference(
            unityForDebug.MainModule.Types.First(t => t.FullName == "UnityEngine.GameObject"));
        // NOTE (audit): a handler named "OnWorldOfOzCellPressed" was originally added here
        // because the WorldOfOzCellOz prefab mentions that name. It turned out the Lands row
        // actually routes through CellButtonPressed (proved from logcat), so that method was
        // dead code — and worse, if any *other* button in that prefab really does use the
        // name, my added method would have toggled the lands flag from the wrong row.
        // Removed: no added method, no cross-wiring, no leftover debug log.
        // (e) WorldOfOzCellData.Refresh(): in the "installed" state the cell shows
        //     buttons[1] (a grey ACTIVE *status badge* with no working click handler),
        //     so an enabled Lands row had nothing to tap. Keep using buttons[0] (the
        //     real green button) in that state and only change its label to "ACTIVE",
        //     so the row stays a working toggle both ways.
        var cellType = types.First(t => t.Name == "WorldOfOzCellData");
        var cellRefresh = cellType.Methods.First(m => m.Name == "Refresh");
        var crIl = cellRefresh.Body.GetILProcessor();
        var crIns = cellRefresh.Body.Instructions;
        bool buttonFixed = false;
        for (int i = 0; i + 1 < crIns.Count; i++)
        {
            if (crIns[i].OpCode == OpCodes.Ldc_I4_1 &&
                crIns[i + 1].Operand is MethodReference eb && eb.Name == "EnableButton")
            {
                crIl.Replace(crIns[i], crIl.Create(OpCodes.Ldc_I4_0));
                buttonFixed = true;
                break;
            }
        }
        Console.WriteLine("=== WorldOfOzCellData.Refresh: enabled state keeps clickable button: " + buttonFixed);
    }

    // ---------------------------------------------------------------------
    // Power-up / achievement banner ("PopupNotification")
    //
    // The banner slides between local y=0 (shown) and y=UpPosition (hidden), and
    // the ONLY thing that actually deactivates it is iTween's oncomplete callback
    // firing "HideComplete" (-> SetBGandLabelActiveRecursively(false)).
    // On this device that callback never fires, so the banner is left parked
    // part-way up, visible forever, and `showingPopup` stays true.
    // Fix: slide further so it clears the screen, give the tween time to finish,
    // and call HideComplete() explicitly as a guaranteed safety net.
    // ---------------------------------------------------------------------
    static void PatchPopup(List<TypeDefinition> types)
    {
        var popup = types.First(t => t.Name == "PopupNotification");

        var start = popup.Methods.First(m => m.Name == "Start");
        var sIl = start.Body.GetILProcessor();
        var sIns = start.Body.Instructions;
        bool raised = false;
        for (int i = 0; i < sIns.Count; i++)
        {
            if (sIns[i].OpCode == OpCodes.Ldc_R4 && sIns[i].Operand is float f && Math.Abs(f - 140f) < 0.01f)
            {
                sIl.Replace(sIns[i], Instruction.Create(OpCodes.Ldc_R4, 300f));
                raised = true;
                break;
            }
        }
        Console.WriteLine("=== PopupNotification: hidden offset 140 -> 300 units: " + raised);

        var iter = types.First(t => t.Name == "<ShowQueued>c__Iterator41");
        var mn = iter.Methods.First(m => m.Name == "MoveNext");
        var mIns = mn.Body.Instructions;
        var il = mn.Body.GetILProcessor();

        // find the offHash load, then the "WaitForSeconds(0.15)" that follows the
        // slide-out tween, and give the 0.25s tween room to finish
        int offIdx = -1;
        for (int i = 0; i < mIns.Count; i++)
            if (mIns[i].Operand is FieldReference fr && fr.Name == "offHash") { offIdx = i; break; }
        if (offIdx < 0) throw new Exception("ShowQueued: offHash not found");

        bool waitFixed = false;
        for (int i = offIdx; i < mIns.Count; i++)
        {
            if (mIns[i].OpCode == OpCodes.Ldc_R4 && mIns[i].Operand is float w && Math.Abs(w - 0.15f) < 0.01f)
            {
                il.Replace(mIns[i], Instruction.Create(OpCodes.Ldc_R4, 0.32f));
                waitFixed = true;
                break;
            }
        }
        Console.WriteLine("=== ShowQueued: post slide-out wait 0.15 -> 0.32s: " + waitFixed);

        // insert HideComplete() right before FadeInEnvProgress() at the end
        var thisField = iter.Fields.First(f => f.Name.EndsWith("f__this"));
        var hideComplete = popup.Methods.First(m => m.Name == "HideComplete");
        int fadeIn = -1;
        for (int i = 0; i < mIns.Count; i++)
            if (mIns[i].Operand is MethodReference mr && mr.Name == "FadeInEnvProgress") { fadeIn = i; break; }
        if (fadeIn < 0) throw new Exception("ShowQueued: FadeInEnvProgress not found");

        var anchor = mIns[fadeIn - 2];
        il.InsertBefore(anchor, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(anchor, il.Create(OpCodes.Ldfld, thisField));
        il.InsertBefore(anchor, il.Create(OpCodes.Call, hideComplete));
        Console.WriteLine("=== ShowQueued: explicit HideComplete() added (hide no longer depends on iTween callback) ===");
    }

    // The banner's *label* is a separate GameObject from the sliding background, so if
    // the show/hide coroutine is killed (the popup object gets deactivated, or iTween's
    // oncomplete never fires) the background slides away but the text is orphaned on
    // screen forever. Make the hide independent of the coroutine:
    //   * Show() records a timestamp
    //   * Update() force-hides once timeOut has elapsed (runs while the popup is active)
    //   * OnDisable() hides the label when the popup object is switched off
    static void PatchPopupWatchdog(ModuleDefinition mod, List<TypeDefinition> types)
    {
        var popup = types.First(t => t.Name == "PopupNotification");
        var unityAsm = mod.AssemblyResolver.Resolve(mod.AssemblyReferences.First(r => r.Name == "UnityEngine"));
        var unityTypes = unityAsm.MainModule.Types;

        var debugLog = mod.ImportReference(unityTypes.First(t => t.FullName == "UnityEngine.Debug")
            .Methods.First(x => x.Name == "Log" && x.Parameters.Count == 1));
        var getTime = mod.ImportReference(unityTypes.First(t => t.FullName == "UnityEngine.Time")
            .Methods.First(x => x.Name == "get_time"));
        var opIneq = mod.ImportReference(unityTypes.First(t => t.FullName == "UnityEngine.Object")
            .Methods.First(x => x.Name == "op_Inequality" && x.Parameters.Count == 2));
        var gameObjectT = mod.ImportReference(unityTypes.First(t => t.FullName == "UnityEngine.GameObject"));
        var getGO = mod.ImportReference(unityTypes.First(t => t.FullName == "UnityEngine.Component")
            .Methods.First(x => x.Name == "get_gameObject"));
        var getActiveSelf = mod.ImportReference(unityTypes.First(t => t.FullName == "UnityEngine.GameObject")
            .Properties.First(p => p.Name == "activeSelf").GetMethod);

        var shownAt = new FieldDefinition("trzShownAt", FieldAttributes.Private, mod.TypeSystem.Single);
        popup.Fields.Add(shownAt);

        var popupLabelField = popup.Fields.First(f => f.Name == "popupLabel");
        var timeOutField = popup.Fields.First(f => f.Name == "timeOut");
        var hideComplete = popup.Methods.First(m => m.Name == "HideComplete");
        var setBg = popup.Methods.First(m => m.Name == "SetBGandLabelActiveRecursively");

        // Show(): trzShownAt = Time.time
        var show = popup.Methods.First(m => m.Name == "Show");
        var shIl = show.Body.GetILProcessor();
        var shFirst = show.Body.Instructions.First();
        shIl.InsertBefore(shFirst, shIl.Create(OpCodes.Ldarg_0));
        shIl.InsertBefore(shFirst, shIl.Create(OpCodes.Call, getTime));
        shIl.InsertBefore(shFirst, shIl.Create(OpCodes.Stfld, shownAt));

        // Update(): watchdog
        var upd = popup.Methods.First(m => m.Name == "Update");
        var uIl = upd.Body.GetILProcessor();
        var uIns = upd.Body.Instructions;
        var finalRet = uIns.Last();
        if (finalRet.OpCode != OpCodes.Ret) throw new Exception("PopupNotification.Update: last instruction is not ret");

        void Emit(Instruction i) => uIl.InsertBefore(finalRet, i);
        Emit(uIl.Create(OpCodes.Ldarg_0));
        Emit(uIl.Create(OpCodes.Ldfld, popupLabelField));
        Emit(uIl.Create(OpCodes.Ldnull));
        Emit(uIl.Create(OpCodes.Call, opIneq));
        Emit(uIl.Create(OpCodes.Brfalse, finalRet));
        Emit(uIl.Create(OpCodes.Ldarg_0));
        Emit(uIl.Create(OpCodes.Ldfld, popupLabelField));
        Emit(uIl.Create(OpCodes.Callvirt, getGO));
        Emit(uIl.Create(OpCodes.Callvirt, getActiveSelf));
        Emit(uIl.Create(OpCodes.Brfalse, finalRet));
        Emit(uIl.Create(OpCodes.Call, getTime));
        Emit(uIl.Create(OpCodes.Ldarg_0));
        Emit(uIl.Create(OpCodes.Ldfld, shownAt));
        Emit(uIl.Create(OpCodes.Sub));
        Emit(uIl.Create(OpCodes.Ldarg_0));
        Emit(uIl.Create(OpCodes.Ldfld, timeOutField));
        Emit(uIl.Create(OpCodes.Ldc_R4, 0.6f));
        Emit(uIl.Create(OpCodes.Add));
        Emit(uIl.Create(OpCodes.Ble_Un, finalRet));
        Emit(uIl.Create(OpCodes.Ldarg_0));
        Emit(uIl.Create(OpCodes.Call, hideComplete));

        // OnDisable(): hide the label when the popup object is switched off
        var onDisable = new MethodDefinition("OnDisable",
            MethodAttributes.Private | MethodAttributes.HideBySig, mod.TypeSystem.Void);
        popup.Methods.Add(onDisable);
        var od = onDisable.Body.GetILProcessor();
        od.Append(od.Create(OpCodes.Ldarg_0));
        od.Append(od.Create(OpCodes.Ldc_I4_0));
        od.Append(od.Create(OpCodes.Call, setBg));
        od.Append(od.Create(OpCodes.Ret));

        Console.WriteLine("=== PopupNotification: watchdog in Update + OnDisable + Show timestamp added ===");

        // The hide/show of the banner's pieces goes through GameObject.SetActiveRecursively,
        // which is the obsolete Unity 3.x API. Swap it for SetActive so the label and
        // background really get switched off.
        var setActive = mod.ImportReference(unityTypes.First(t => t.FullName == "UnityEngine.GameObject")
            .Methods.First(m => m.Name == "SetActive" && m.Parameters.Count == 1));
        var setBgMethod = popup.Methods.First(m => m.Name == "SetBGandLabelActiveRecursively");
        int swapped = 0;
        foreach (var i in setBgMethod.Body.Instructions)
        {
            if (i.Operand is MethodReference mr && mr.Name == "SetActiveRecursively")
            {
                i.Operand = setActive;
                swapped++;
            }
        }
        Console.WriteLine("=== SetBGandLabelActiveRecursively: SetActiveRecursively -> SetActive x" + swapped);
    }

    // The pickup name ("Mega Coin", "Destiny Card", "Gem", ...) is BonusButtons.DescriptionLabel.
    // ShowText(false) lerps it to local y=300 to get it off screen, but that is only ~200 units
    // above its shown position (y=100) so the text ends up parked just above the HUD, still
    // visible, and every new pickup re-writes it. Push the hidden target far off screen.
    static void PatchBonusButtons(List<TypeDefinition> types)
    {
        var it = types.First(t => t.Name == "<ShowText>c__Iterator3B");
        var mn = it.Methods.First(m => m.Name == "MoveNext");
        var ins = mn.Body.Instructions;
        bool done = false;
        for (int i = 1; i + 1 < ins.Count; i++)
        {
            if (ins[i].OpCode == OpCodes.Ldc_R4 && ins[i].Operand is float v && Math.Abs(v - 300f) < 0.01f &&
                ins[i - 1].OpCode == OpCodes.Ldc_R4 && ins[i - 1].Operand is float v0 && Math.Abs(v0) < 0.01f &&
                ins[i + 1].OpCode == OpCodes.Ldc_R4 && ins[i + 1].Operand is float v2 && Math.Abs(v2 + 5f) < 0.01f)
            {
                ins[i].Operand = 1200f;
                done = true;
                break;
            }
        }
        Console.WriteLine("=== BonusButtons.ShowText: hidden Y 300 -> 1200: " + done);
        if (!done) throw new Exception("ShowText: hidden position not found");
    }

    // Give the player a fixed wallet on every profile load, by setting the balance at the
    // end of both PlayerStats constructors (one for a fresh profile, one when loading the
    // JSON save). The save file itself is left untouched.
    const int GrantCoins = 999999;
    const int GrantGems = 1000;

    static void PatchCurrency(List<TypeDefinition> types)
    {
        var ps = types.First(t => t.Name == "PlayerStats");
        var coinField = ps.Fields.First(f => f.Name == "coinCount");
        var gemField = ps.Fields.First(f => f.Name == "specialCurrencyCount");
        int patched = 0;
        foreach (var ctor in ps.Methods.Where(m => m.IsConstructor && !m.IsStatic && m.HasBody).ToList())
        {
            var il = ctor.Body.GetILProcessor();
            var ret = ctor.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret);
            il.InsertBefore(ret, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(ret, il.Create(OpCodes.Ldc_I4, GrantCoins));
            il.InsertBefore(ret, il.Create(OpCodes.Stfld, coinField));
            il.InsertBefore(ret, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(ret, il.Create(OpCodes.Ldc_I4, GrantGems));
            il.InsertBefore(ret, il.Create(OpCodes.Stfld, gemField));
            ctor.Body.MaxStackSize = Math.Max(ctor.Body.MaxStackSize, 2);
            patched++;
        }
        Console.WriteLine("=== PlayerStats ctors patched with wallet " + GrantCoins + " coins / " + GrantGems + " gems: " + patched);
    }

    static void PatchPopupLog(ModuleDefinition mod, List<TypeDefinition> types)
    {
        var unityAsm = mod.AssemblyResolver.Resolve(mod.AssemblyReferences.First(r => r.Name == "UnityEngine"));
        var debugLog = mod.ImportReference(
            unityAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Debug")
                .Methods.First(x => x.Name == "Log" && x.Parameters.Count == 1));
        var popup = types.First(t => t.Name == "PopupNotification");
        var hc = popup.Methods.First(m => m.Name == "HideComplete");
        var il = hc.Body.GetILProcessor();
        var first = hc.Body.Instructions.First();
        il.InsertBefore(first, il.Create(OpCodes.Ldstr, "trz: popup HideComplete ran"));
        il.InsertBefore(first, il.Create(OpCodes.Call, debugLog));
        Console.WriteLine("=== PopupNotification.HideComplete: temporary log added ===");
    }

    static int Main(string[] args)
    {
        var managedDir = args[0];
        var inDll = Path.Combine(managedDir, "Assembly-CSharp.dll");
        var outDll = Path.Combine(managedDir, "Assembly-CSharp_new.dll");

        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(managedDir);
        var asm = AssemblyDefinition.ReadAssembly(inDll, new ReaderParameters { AssemblyResolver = resolver });
        var types = asm.MainModule.Types.SelectMany(AllTypes).ToList();

        PatchUIRoot(asm.MainModule, types);
        PatchUIAnchor(types);
        PatchLands(asm.MainModule, types);
        PatchPopup(types);
        PatchPopupWatchdog(asm.MainModule, types);
        PatchBonusButtons(types);
        PatchCurrency(types);

        asm.Write(outDll);
        asm.Dispose();

        // Verify from disk
        var r2 = new DefaultAssemblyResolver();
        r2.AddSearchDirectory(managedDir);
        using var check = AssemblyDefinition.ReadAssembly(outDll, new ReaderParameters { AssemblyResolver = r2 });
        var t2 = check.MainModule.Types.SelectMany(AllTypes).ToList();

        var upd = t2.First(t => t.Name == "UIRoot").Methods.First(m => m.Name == "Update");
        Console.WriteLine("=== UIRoot.Update (patched) ===");
        Console.WriteLine(DumpIl(upd).Split('\n').Take(12).Aggregate((a, b) => a + "\n" + b));

        var anc = t2.First(t => t.Name == "UIAnchor").Methods.First(m => m.Name == "Update");
        var lines = DumpIl(anc).Split('\n').ToList();
        int k = lines.FindIndex(l => l.Contains("get_yMax"));
        Console.WriteLine("=== UIAnchor.Update around top-anchor (patched) ===");
        for (int i = Math.Max(0, k - 1); i <= Math.Min(lines.Count - 2, k + 3); i++) Console.WriteLine(lines[i]);
        return 0;
    }
}
