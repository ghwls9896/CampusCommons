using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace CampusCommons.Webcam.Editor
{
    public static class StudyAvatarSetup
    {
        const string Source = "Assets/SunboxGames/Avatars/";
        const string Destination = "Assets/Resources/TeamAvatar";
        const string Symbol = "CAMPUS_SUNBOX_AVATAR";
        const string Menu = "CampusCommons/Setup/Prepare Sunbox Avatar";

        [MenuItem(Menu)]
        public static void Prepare()
        {
            string avatar = Source + "Prefabs/Avatar.prefab";
            string controller = Source + "Animations/AvatarAnimator_Locomotion.controller";
            if (!AssetDatabase.LoadAssetAtPath<GameObject>(avatar) ||
                !AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(controller))
                throw new InvalidOperationException(
                    "Package Manager > My Assets에서 Stylized Customizable Avatars FREE를 이 프로젝트에 Import한 뒤 다시 실행하세요.");

            if (!AssetDatabase.IsValidFolder(Destination))
                AssetDatabase.CreateFolder("Assets/Resources", "TeamAvatar");
            CopyIfMissing<GameObject>(avatar, Destination + "/LibraryAvatar.prefab");
            CopyIfMissing<RuntimeAnimatorController>(controller, Destination + "/LibraryMovement.controller");

            var target = NamedBuildTarget.Standalone;
            PlayerSettings.GetScriptingDefineSymbols(target, out string[] symbols);
            if (!symbols.Contains(Symbol))
                PlayerSettings.SetScriptingDefineSymbols(target, symbols.Append(Symbol).ToArray());
            Debug.Log("Sunbox 아바타 설정 완료. Unity 컴파일이 끝나면 로비에서 Play를 누르세요.");
        }

        static void CopyIfMissing<T>(string source, string destination) where T : UnityEngine.Object
        {
            if (AssetDatabase.LoadAssetAtPath<T>(destination)) return;
            if (File.Exists(destination))
                throw new InvalidOperationException("기존 파일의 에셋 유형을 확인하세요. " + destination);
            if (!AssetDatabase.CopyAsset(source, destination))
                throw new IOException("아바타 에셋을 복사하지 못했습니다. " + destination);
        }

        internal static void ValidateForBuild()
        {
#if CAMPUS_SUNBOX_AVATAR
            var prefab = Resources.Load<GameObject>("TeamAvatar/LibraryAvatar");
            var movement = Resources.Load<RuntimeAnimatorController>("TeamAvatar/LibraryMovement");
            if (prefab && prefab.GetComponentInChildren<Sunbox.Avatars.AvatarCustomization>(true) && movement)
                return;
#endif
            throw new BuildFailedException("Sunbox 아바타 준비가 필요합니다. " + Menu + " 실행 후 다시 빌드하세요. docs/AVATAR_SETUP.md");
        }
    }
}
