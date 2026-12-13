using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace CampusCommons.LiarGame.Editor
{
    // Keep the licensed package local. The session prefab already stores its original GUIDs.
    public sealed class LiarNpcSetup : AssetPostprocessor, IPreprocessBuildWithReport
    {
        const string AssetRoot = "Assets/JKT_Art";
        const string Package = "JKTimmons/3D ModelsCharactersAnimals/Lovely Animals PACK.unitypackage";
        const string PackageHash = "4bd62118757606d8e18911703c063876525b52595a0a2cd053f705af4edbf85e";
        const string Instructions = "Package Manager > My Assets에서 Lovely Animals PACK을 내려받아 Import하세요. " +
            "https://assetstore.unity.com/packages/3d/characters/animals/lovely-animals-pack-92629";
        const string Pending = "CampusCommons.LiarNpcImport";
        static bool Importing => SessionState.GetBool(Pending, false);

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved,
            string[] movedFrom, bool didDomainReload)
        {
            if (!didDomainReload || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (Importing) WhenReady(ReportReady);
            else if (!Directory.Exists(AssetRoot)) Prepare();
        }

        [InitializeOnLoadMethod]
        static void GuardEarlyPlay()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.ExitingEditMode || !Importing) return;
                if (Ready()) { SessionState.EraseBool(Pending); return; }
                EditorApplication.isPlaying = false;
                Debug.Log("라이어룸 NPC를 준비한 뒤 게임을 시작합니다.");
                WhenReady(EditorApplication.EnterPlaymode);
            };
        }

        static IEnumerable<string> PackagePaths()
        {
            string cache = Environment.GetEnvironmentVariable("ASSETSTORE_CACHE_PATH");
            if (!string.IsNullOrWhiteSpace(cache))
            {
                yield return Path.Combine(cache, Package);
                yield return Path.Combine(cache, "Asset Store-5.x", Package);
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#if UNITY_EDITOR_OSX
            string unity = Path.Combine(home, "Library", "Unity");
#elif UNITY_EDITOR_WIN
            string unity = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Unity");
#else
            string unity = Path.Combine(home, ".local", "share", "unity3d");
#endif
            yield return Path.Combine(unity, "Asset Store-5.x", Package);
        }

        [MenuItem("CampusCommons/Setup/Prepare Liar NPCs")]
        public static void Prepare()
        {
            if (Importing || Ready()) return;
            // Never replace a developer's edits or silently import an unknown package version.
            if (Directory.Exists(AssetRoot))
            {
                Debug.LogWarning("라이어룸 캐릭터 파일이 일부 누락되어 기존 폴더를 유지합니다. " + Instructions);
                return;
            }
            foreach (string package in PackagePaths())
            {
                if (!File.Exists(package)) continue;
                using (var stream = File.OpenRead(package))
                using (var hash = SHA256.Create())
                {
                    var actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
                    if (!string.Equals(actual, PackageHash, StringComparison.OrdinalIgnoreCase)) continue;
                }
                Debug.Log("라이어룸 NPC 6명의 모델을 Unity 캐시에서 가져옵니다.");
                SessionState.SetBool(Pending, true);
                try { AssetDatabase.ImportPackage(package, false); }
                catch { SessionState.EraseBool(Pending); throw; }
                WhenReady(ReportReady);
                return;
            }
            Debug.LogWarning("라이어룸 NPC 패키지를 찾지 못했거나 버전이 다릅니다. " + Instructions);
        }

        static void ReportReady() => Debug.Log("라이어룸 NPC 6명 준비 완료");

        // ImportPackage finishes on a later editor update. Do not start Play Mode or
        // a batch build while the prefab references are still unresolved.
        internal static void WhenReady(Action next)
        {
            if (Ready()) { SessionState.EraseBool(Pending); next(); return; }
            if (!Importing) throw new BuildFailedException(Instructions);
            double deadline = EditorApplication.timeSinceStartup + 120;
            double checkAt = 0;
            void WaitForModels()
            {
                double now = EditorApplication.timeSinceStartup;
                if (now < checkAt || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
                checkAt = now + .25;
                bool ready = Ready();
                if (!ready && now < deadline) return;
                EditorApplication.update -= WaitForModels;
                SessionState.EraseBool(Pending);
                if (ready) next();
                else
                {
                    Debug.LogError("라이어룸 캐릭터 가져오기 시간 초과. " + Instructions);
                    if (Application.isBatchMode) EditorApplication.Exit(1);
                }
            }
            EditorApplication.update += WaitForModels;
        }

        static bool Ready()
        {
            var session = Resources.Load<LiarGame3DStage>("LiarGame/MafiaSession");
            if (!session) return false;
            using var data = new SerializedObject(session);
            var slots = data.FindProperty("npcPrefabs");
            if (slots == null || slots.arraySize != 6) return false;
            for (int i = 0; i < slots.arraySize; i++)
            {
                var model = slots.GetArrayElementAtIndex(i).objectReferenceValue as GameObject;
                if (!model) return false;
                bool visible = false;
                foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                {
                    if (!renderer.enabled || !renderer.sharedMaterial) continue;
                    if ((renderer is SkinnedMeshRenderer skin && skin.sharedMesh) ||
                        (renderer.TryGetComponent<MeshFilter>(out var mesh) && mesh.sharedMesh))
                    { visible = true; break; }
                }
                if (!visible) return false;
            }
            return true;
        }

        public int callbackOrder => -10;
        public void OnPreprocessBuild(BuildReport report)
        {
            if (!Ready()) throw new BuildFailedException("라이어룸 NPC 6명의 모델을 확인할 수 없습니다. " +
                "CampusCommons > Setup > Prepare Liar NPCs를 실행하세요. " + Instructions);
        }
    }
}
