using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Hapbeat.Scene;

namespace Hapbeat.Boxing.Editor
{
    /// <summary>
    /// The Scene recording of a whole round for the demo page's PV (Hapbeat Studio's Scene tab; the PV is cut from it):
    /// the plain round (3-2-1 countdown, gong, the opponent's own AI with a fixed seed) against a scripted player who
    /// guards, blocks / takes / slips the opponent's attacks and punches into the openings (the 2026-10 PV capture's
    /// player, dev-notes/devtools-site/showcase-capture/boxing in the SDK workspace), until a few seconds of the result
    /// (KNOCKOUT - YOU WIN, or the round's end). Rendered at a fixed 30 fps, 1280x720, from the player's eye (no sound,
    /// nothing sent to Hapbeat devices). The board, the score and the health bars stay as the player sees them; the
    /// status line (input mode, HAPTICS OFF, the EYE size probe) is hidden.
    /// Writes Saved/MatchRecord/frames/f&lt;frame&gt;.png and the recording log Saved/MatchRecord/events.jsonl
    /// (HapbeatSceneLog): every contact the game reported (BoxingFeedback.Reported) as the cue table names it, no takes.
    /// `hapbeat-helper scene session --config hapbeat-scene-match.json` builds Saved/HapticViewer from it.
    /// BoxingHapticRecord (one take per cue, hapbeat-scene.json) is the separate recording of every cue.
    ///
    /// Run: Unity -batchmode -quit -projectPath &lt;project&gt; -executeMethod Hapbeat.Boxing.Editor.BoxingMatchRecord.Run (with graphics).
    /// </summary>
    public static class BoxingMatchRecord
    {
        public const int Fps = 30;
        /// <summary>Game steps per frame: the game runs at 90 Hz as on the headset.</summary>
        public const int SubSteps = 3;
        public const int Width = 1280;
        public const int Height = 720;
        /// <summary>The 2026-10 PV's view: a near-level eye, the opponent and the own gloves in view.</summary>
        public const float FieldOfView = 62f, PitchDegrees = -1.5f;
        /// <summary>The camera's near plane for the recording only (metres; the scene's is 0.045).</summary>
        public const float NearClip = .005f;
        /// <summary>The opponent's AI seed (BoxingOpponent): the same run gives the same round.</summary>
        public const int Seed = 1;
        /// <summary>Seconds of the result kept after the round ends (before the next round would start).</summary>
        public const float ResultSeconds = 3f;
        /// <summary>The run fails when the round has not ended by then (countdown + round + margin).</summary>
        public const float MaximumSeconds = 90f;
        public const string Frames = "Saved/MatchRecord/frames", Log = "Saved/MatchRecord/events.jsonl";

        public static void Run()
        {
            var root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            // hapbeat-scene-match.json frames: a folder of this recording's f<frame>.png only.
            var frames = Path.Combine(root, Frames);
            Directory.CreateDirectory(frames);
            foreach (var old in Directory.GetFiles(frames, "f*.png")) File.Delete(old);

            EditorSceneManager.OpenScene(BoxingProject.ScenePath);
            var game = UnityEngine.Object.FindFirstObjectByType<BoxingGame>();
            // Silent: no PC audio and no Hapbeat output (the SDK root stays off; batch mode blocks both as well). In memory
            // only: the scene is never saved.
            bool restoreMute = EditorUtility.audioMasterMute;
            EditorUtility.audioMasterMute = true;
            foreach (var source in UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include, FindObjectsSortMode.None)) source.mute = true;
            game.feedback.forceSilent = true; game.feedback.sdkRoot.SetActive(false);
            Debug.Log("MATCH_RECORD_SAFETY canSend=" + game.feedback.CanSend + " batch=" + Application.isBatchMode + " sdkRoot=" + game.feedback.sdkRoot.activeSelf + " masterMute=" + EditorUtility.audioMasterMute);
            if (game.feedback.CanSend) throw new Exception("MATCH_RECORD_FAILED: the feedback could send");
            // The opponent's AI and the sound / clip picks from a fixed seed (Initialize only makes an opponent when there is none).
            typeof(BoxingGame).GetProperty(nameof(BoxingGame.Opponent)).SetValue(game, new BoxingOpponent(game.tuning, Seed));
            UnityEngine.Random.InitState(Seed);
            game.Initialize(); game.menu.Close();
            game.presentation.statusText.enabled = false;

            var camera = game.input.headCamera;
            camera.fieldOfView = FieldOfView; camera.aspect = Width / (float)Height;
            // An opponent's punch to the face reaches the eye: the scene's near plane (4.5 cm) cut the glove open there.
            camera.nearClipPlane = NearClip;
            var target = new RenderTexture(Width, Height, 24); target.Create();
            var pixels = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            // Editor render requests can reuse cached skinning matrices: the opponent is drawn from its bones
            // baked every frame (as BoxingHapticRecord), not by its skinned renderer.
            var skin = game.presentation.enemyAvatar.skin; var skinned = new Mesh();
            var baked = new GameObject("Match record skin"); baked.transform.SetParent(skin.transform, false);
            baked.AddComponent<MeshFilter>().sharedMesh = skinned; baked.AddComponent<MeshRenderer>().sharedMaterials = skin.sharedMaterials;
            skin.enabled = false;

            // The contact flash (hit ring, impact text) counts down by Time.unscaledDeltaTime in BoxingPresentation.Render,
            // which this one editor call never advances: before each step the flash gets that back, and the game step is
            // taken off instead, so it lasts as long as on the headset.
            var flashField = typeof(BoxingPresentation).GetField("flashTime", BindingFlags.NonPublic | BindingFlags.Instance);
            float editorDelta = Time.unscaledDeltaTime, flashLeft = 0;
            bool flashed = false;
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "MATCH_RECORD unscaledDeltaTime={0:0.0000}", editorDelta));
            // A flash starts at 0.28 s and Render takes this off at once: a larger value would hide it before it is read back.
            if (flashField == null || editorDelta >= .25f) throw new Exception("MATCH_RECORD_FAILED: cannot time the contact flash (unscaledDeltaTime " + editorDelta + ")");

            int frame = 0;
            float dt = 1f / (Fps * SubSteps);
            var fired = new List<(int frame, BoxingImpact impact)>();
            string Hand(BoxingImpact i) => BoxingFeedback.CueIndex(i) >= BoxingFeedback.WristCues ? "both" : i.zone == ImpactZone.LeftGlove ? "left" : "right";
            HapbeatSceneLog.Begin("boxing-vr", Fps, Log);
            // An impact belongs to the frame rendered after the step in which it fired.
            game.feedback.Reported += impact =>
            {
                fired.Add((frame, impact)); flashed = true;
                // The acting hand matters only to the wrist cues (at: hand); hit_body plays at the neck.
                bool wrist = BoxingFeedback.CueIndex(impact) < BoxingFeedback.WristCues;
                HapbeatSceneLog.Cue(frame, BoxingHapticImport.TableCue(BoxingFeedback.CueName(impact)), wrist ? Hand(impact) : null, impact.gain,
                    note: string.Format(CultureInfo.InvariantCulture, "{0} {1}, {2:0.00} m/s, gain {3:0.00}", impact.zone, impact.surface, impact.relativeSpeed, impact.gain));
            };

            var player = new MatchPlayer(game);
            game.input.SetTestPose(player.Pose(0, 0));
            game.StartRound();
            float resultTime = 0;
            while (true)
            {
                BoxerPose pose = default;
                for (int i = 1; i <= SubSteps; i++)
                {
                    float t = (frame * SubSteps + i) * dt;
                    pose = player.Pose(t, dt);
                    game.input.SetTestPose(pose);
                    float before = flashLeft + editorDelta;
                    flashField.SetValue(game.presentation, before); flashed = false;
                    game.Simulate(dt, pose);
                    // A step that drew nothing (the start's HOLD STILL) leaves the value as it was.
                    float after = (float)flashField.GetValue(game.presentation);
                    flashLeft = Mathf.Max(0, (flashed ? after + editorDelta : after == before ? flashLeft : after) - dt);
                }
                camera.transform.SetPositionAndRotation(player.Head - player.HeadRotation * Vector3.forward * PullBack(game.Opponent, player.Head), player.HeadRotation);
                // The frame's board, gloves and flash as the headset draws them after this step (no game time passes).
                flashField.SetValue(game.presentation, flashLeft + editorDelta);
                game.presentation.Render(game, pose, true);
                skin.BakeMesh(skinned);
                var scale = skin.transform.localScale;
                baked.transform.localScale = new Vector3(1 / scale.x, 1 / scale.y, 1 / scale.z);
                RenderPipeline.SubmitRenderRequest(camera, request);
                var old = RenderTexture.active; RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                RenderTexture.active = old;
                File.WriteAllBytes(Path.Combine(frames, "f" + frame.ToString("D5") + ".png"), pixels.EncodeToPNG());
                frame++;
                if (game.Round.Phase == BoxingPhase.Results && (resultTime += 1f / Fps) >= ResultSeconds - 1e-4f) break;
                if (frame >= MaximumSeconds * Fps)
                {
                    HapbeatSceneLog.Fail("the round did not end in " + MaximumSeconds + " s", frame);
                    HapbeatSceneLog.End(frame);
                    throw new Exception("MATCH_RECORD_FAILED: the round did not end in " + MaximumSeconds + " s (phase " + game.Round.Phase + ")");
                }
            }
            target.Release();
            skin.enabled = true; UnityEngine.Object.DestroyImmediate(baked); UnityEngine.Object.DestroyImmediate(skinned);
            HapbeatSceneLog.End(frame);
            EditorUtility.audioMasterMute = restoreMute;

            foreach (var (at, impact) in fired)
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "MATCH_RECORD_CUE frame={0} t={1:0.000} cue={2} hand={3} zone={4} speed={5:0.00} gain={6:0.000}",
                    at, at / (float)Fps, BoxingHapticImport.TableCue(BoxingFeedback.CueName(impact)), Hand(impact), impact.zone, impact.relativeSpeed, impact.gain));
            var round = game.Round;
            if (fired.Count == 0) throw new Exception("MATCH_RECORD_FAILED: no contact in the round");
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "MATCH_RECORD_COMPLETE frames={0} seconds={1:0.00} events={2} outcome={3} knockout={4} player={5:0} opponent={6:0} hits={7} blocks={8} taken={9} dodges={10} cues={11}",
                frame, frame / (float)Fps, fired.Count, round.Outcome, round.PlayerHealth <= 0 || round.EnemyHealth <= 0, round.PlayerHealth, round.EnemyHealth,
                round.Hits, round.Blocks, round.Taken, round.Dodges,
                string.Join(",", fired.GroupBy(f => BoxingHapticImport.TableCue(BoxingFeedback.CueName(f.impact))).OrderBy(g => g.Key).Select(g => g.Key + "x" + g.Count()))));
        }

        /// <summary>
        /// How far the drawn eye stays behind the game's head (metres, the recording only): an opponent's glove closer
        /// than PullStart pulls it back, up to PullMaximum at the face, so a punch to the face does not fill the view.
        /// The game (contacts, the player's pose) keeps the head where it is.
        /// </summary>
        public const float PullStart = .4f, PullFull = .15f, PullMaximum = .15f;
        private static float PullBack(BoxingOpponent o, Vector3 head)
        {
            float d = Mathf.Min(Vector3.Distance(o.Left, head), Vector3.Distance(o.Right, head));
            return PullMaximum * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(PullStart, PullFull, d));
        }

        /// <summary>
        /// The scripted player (the 2026-10 PV capture's ShowcaseDirector): a weaving guard; each opponent attack is
        /// blocked (B), taken with the gloves down (T, head attacks only) or slipped (D) in the order of Responses; the
        /// player punches (hooks, straights, a body hook) into the openings while the opponent is idle, one punch or
        /// combo per opponent attack. Every pose goes through the game's own BoxingGame.Simulate (BoxingInput.SetTestPose).
        /// </summary>
        private sealed class MatchPlayer
        {
            public const float Eye = 1.65f, StartZ = .2f, PunchPause = .3f;
            public const string Responses = "BTBDBBTBDBBTBDB";
            public Vector3 Head { get; private set; }
            public Quaternion HeadRotation { get; private set; }
            private readonly BoxingGame g;
            private readonly BoxingTuning tu;
            private readonly Vector3 h0 = new Vector3(0, Eye, StartZ);
            private Vector3 lRel, rRel, leRel, reRel; private bool primed;
            private float lean, duck;
            // Punch: side -1 = left, +1 = right; kind 0 head straight, 1 body straight, 2 head hook, 3 body hook.
            private int punchSide, punchKind, punchIndex; private float punchT, cooldown;
            private Vector3 punchFrom, punchTo, punchCtrl, punchRel;
            private bool defending; private int defAttack = -1; private char resp = 'B';
            private int budget = 1, seenCompleted; private bool inCombo;
            // Combos (PauseAfter ends a combo): L hook | L jab + R body | R hook | L body hook + R straight | L hook | R hook
            private static readonly int[] Sides = { -1, -1, 1, 1, -1, 1, -1, 1 };
            private static readonly int[] Kinds = { 2, 0, 1, 2, 3, 0, 2, 2 };
            private static readonly bool[] PauseAfter = { true, false, true, true, false, true, true, true };
            private const float Windup = .07f, Hold = .06f, Retract = .24f;
            private float Extend => punchKind >= 2 ? .17f : .13f;

            public MatchPlayer(BoxingGame game) { g = game; tu = game.tuning; }

            private static Vector3 Guard(int side) => new Vector3(side * .185f, side < 0 ? -.12f : -.135f, side < 0 ? .33f : .31f);
            private static Vector3 GuardElbow(int side) => new Vector3(side * .23f, -.50f, .10f);
            private static Vector3 Shoulder(int side) => new Vector3(side * .19f, -.27f, .02f);
            private static Vector3 Smooth(Vector3 a, Vector3 b, float rate, float dt) => dt <= 0 ? b : Vector3.Lerp(a, b, 1 - Mathf.Exp(-rate * dt));

            public BoxerPose Pose(float t, float dt)
            {
                var o = g.Opponent;
                bool fighting = g.Round.Phase == BoxingPhase.Fighting;
                bool threat = fighting && (o.Telegraphing || o.Striking);
                if (threat && o.AttackId != defAttack)
                {
                    defAttack = o.AttackId; defending = true;
                    resp = o.AttackId - 1 < Responses.Length ? Responses[o.AttackId - 1] : 'B';
                    bool headAttack = o.Attack == BoxingAttack.HeadStraight || o.Attack == BoxingAttack.HeadHook;
                    if (!headAttack && resp != 'B') resp = 'B';
                    if (punchSide != 0 && punchT < Windup + Extend + Hold) punchT = Windup + Extend + Hold; // abort into retract
                }
                if (defending && !threat && o.MotionWeight < .25f) defending = false;
                int s = o.AttackLeft ? -1 : 1; // the opponent's left fist is on the player's left (world -x)

                // Head: idle weave + slip.
                float leanTarget = defending && resp == 'D' ? -s * .30f : 0, duckTarget = defending && resp == 'D' ? .07f : 0;
                lean = dt > 0 ? Mathf.Lerp(lean, leanTarget, 1 - Mathf.Exp(-11 * dt)) : leanTarget;
                duck = dt > 0 ? Mathf.Lerp(duck, duckTarget, 1 - Mathf.Exp(-11 * dt)) : duckTarget;
                float ext = 0;
                if (punchSide != 0)
                {
                    float u = punchT / (Windup + Extend + Hold + Retract);
                    ext = Mathf.Sin(Mathf.Clamp01(u) * Mathf.PI);
                }
                var head = h0 + new Vector3(.028f * Mathf.Sin(1.3f * t) + .008f * Mathf.Sin(3.1f * t) + lean - punchSide * .035f * ext,
                    .012f * Mathf.Sin(2.6f * t + 1) - duck - .015f * ext, .03f * ext);
                float yaw = 1.2f * Mathf.Sin(.9f * t) - punchSide * 1.5f * ext + lean * 6f;
                float roll = .5f * Mathf.Sin(1.3f * t) + punchSide * .8f * ext - lean * 6f;
                var headRot = Quaternion.Euler(PitchDegrees + .6f * Mathf.Sin(1.7f * t), yaw, roll);

                // Non-punch glove targets (relative to the head).
                Vector3 tl = Guard(-1), tr = Guard(1), el = GuardElbow(-1), er = GuardElbow(1);
                if (defending)
                {
                    if (resp == 'T') { tl = new Vector3(-.21f, -.28f, .30f); tr = new Vector3(.21f, -.30f, .28f); el = new Vector3(-.24f, -.6f, .1f); er = new Vector3(.24f, -.6f, .1f); }
                    else if (resp == 'B')
                    {
                        Vector3 gp, ep;
                        switch (o.Attack)
                        {
                            case BoxingAttack.HeadStraight:
                                tl = new Vector3(-.075f, -.03f, .25f); tr = new Vector3(.075f, -.03f, .25f);
                                el = new Vector3(-.12f, -.45f, .12f); er = new Vector3(.12f, -.45f, .12f);
                                gp = s < 0 ? tl : tr; ep = s < 0 ? el : er; break;
                            case BoxingAttack.HeadHook: gp = new Vector3(s * .20f, 0f, .18f); ep = new Vector3(s * .24f, -.40f, .16f); break;
                            case BoxingAttack.BodyStraight: gp = new Vector3(s * .05f, -.36f, .26f); ep = new Vector3(s * .25f, -.50f, .10f); break;
                            default: gp = new Vector3(s * .17f, -.30f, .14f); ep = new Vector3(s * .20f, -.58f, .06f); break;
                        }
                        if (s < 0) { tl = gp; el = ep; } else { tr = gp; er = ep; }
                    }
                }

                // Offense: punch into openings while the opponent is idle.
                cooldown -= dt;
                if (!fighting) { budget = 1; seenCompleted = 0; }
                if (fighting && o.CompletedAttacks > seenCompleted) { budget = Mathf.Min(1, budget + o.CompletedAttacks - seenCompleted); seenCompleted = o.CompletedAttacks; }
                if (punchSide == 0 && !defending && fighting && cooldown <= 0 && (budget > 0 || inCombo) && !o.Telegraphing && !o.Striking && o.MotionWeight < .05f && t > 0)
                {
                    if (!inCombo) budget--;
                    StartPunch(o, head);
                    inCombo = !PauseAfter[punchIndex % PauseAfter.Length];
                }

                float rate = defending ? 16 : 10;
                if (!primed) { lRel = tl; rRel = tr; leRel = el; reRel = er; primed = true; }
                lRel = Smooth(lRel, tl, rate, dt); rRel = Smooth(rRel, tr, rate, dt);
                leRel = Smooth(leRel, el, rate, dt); reRel = Smooth(reRel, er, rate, dt);
                Vector3 left = head + lRel, right = head + rRel, lElbow = head + leRel, rElbow = head + reRel;

                if (punchSide != 0)
                {
                    punchT += dt;
                    Vector3 guardRel = punchSide < 0 ? lRel : rRel;
                    Vector3 guardElbow = punchSide < 0 ? leRel : reRel;
                    Vector3 p, e;
                    float total = Windup + Extend + Hold + Retract;
                    Vector3 hookElbow = punchTo + new Vector3(punchSide * .30f, punchKind == 3 ? -.10f : -.07f, -.16f);
                    Vector3 straightElbow = Shoulder(punchSide) + new Vector3(0, 0, .05f);
                    if (punchT < Windup)
                    {
                        float u = Mathf.Sin(punchT / Windup * Mathf.PI * .5f);
                        p = punchFrom + new Vector3(0, -.02f, -.035f) * u; e = guardElbow;
                    }
                    else if (punchT < Windup + Extend + Hold)
                    {
                        float u = Mathf.Clamp01((punchT - Windup) / Extend);
                        UpdatePunchTarget(o, head);
                        Vector3 start = punchFrom + new Vector3(0, -.02f, -.035f);
                        if (punchKind < 2)
                        {
                            float ux = 1 - Mathf.Pow(1 - u, 2.5f), uz = Mathf.Pow(u, 1.6f);
                            p = new Vector3(Mathf.Lerp(start.x, punchTo.x, ux), Mathf.Lerp(start.y, punchTo.y, uz), Mathf.Lerp(start.z, punchTo.z, uz));
                            e = Vector3.Lerp(guardElbow, straightElbow, Mathf.Pow(u, .8f));
                        }
                        else
                        {
                            float b = Mathf.Pow(u, 1.3f);
                            p = (1 - b) * (1 - b) * start + 2 * (1 - b) * b * punchCtrl + b * b * punchTo;
                            e = Vector3.Lerp(guardElbow, hookElbow, Mathf.Pow(u, .7f));
                        }
                        punchRel = p;
                    }
                    else
                    {
                        float u = Mathf.Clamp01((punchT - Windup - Extend - Hold) / Retract);
                        u = u * u * (3 - 2 * u);
                        p = Vector3.Lerp(punchRel, guardRel, u);
                        e = Vector3.Lerp(punchKind < 2 ? straightElbow : hookElbow, guardElbow, u);
                    }
                    if (punchSide < 0) { left = head + p; lElbow = head + e; } else { right = head + p; rElbow = head + e; }
                    if (punchT >= total)
                    {
                        cooldown = PauseAfter[punchIndex % PauseAfter.Length] ? PunchPause : .08f;
                        punchIndex++; punchSide = 0; punchT = 0;
                    }
                }

                Head = head; HeadRotation = headRot;
                return new BoxerPose
                {
                    valid = true, head = head, headRotation = headRot,
                    left = left, right = right,
                    leftRotation = Quaternion.LookRotation(left - lElbow, Vector3.up),
                    rightRotation = Quaternion.LookRotation(right - rElbow, Vector3.up),
                    leftClosed = true, rightClosed = true, headTracked = true, leftTracked = true, rightTracked = true
                };
            }

            private void StartPunch(BoxingOpponent o, Vector3 head)
            {
                punchSide = Sides[punchIndex % Sides.Length];
                punchKind = Kinds[punchIndex % Kinds.Length];
                if (o.Guarding) punchKind = o.BodyGuard ? 2 : 1; // hit the open level
                punchT = 0;
                punchFrom = punchSide < 0 ? lRel : rRel;
                UpdatePunchTarget(o, head);
            }

            private void UpdatePunchTarget(BoxingOpponent o, Vector3 head)
            {
                bool body = punchKind == 1 || punchKind == 3;
                Vector3 c = body ? o.Body : o.Head;
                float reach = (body ? tu.enemyBodyRadius : tu.enemyHeadRadius) + tu.gloveRadius - .035f;
                if (punchKind < 2)
                {
                    Vector3 to = c + new Vector3(0, body ? .03f : 0, -reach);
                    punchTo = to - head;
                }
                else
                {
                    Vector3 to = c + new Vector3(punchSide * reach * .92f, body ? .05f : .01f, -reach * .38f);
                    punchTo = to - head;
                    punchCtrl = new Vector3(c.x + punchSide * .62f, c.y + (body ? .02f : .03f), c.z - .05f) - head;
                }
            }
        }
    }
}
