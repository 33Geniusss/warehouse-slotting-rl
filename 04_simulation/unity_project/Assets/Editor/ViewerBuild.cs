using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using QF.Viewer;

public static class ViewerBuild {
    const string SceneFile="Assets/Viewer/Warehouse.unity";

    [MenuItem("QF/Open 2D Warehouse")]
    public static void Open() {
        if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        EditorSceneManager.OpenScene(SceneFile);
        EditorApplication.isPlaying=true;
    }
    public static void BuildWindows() {
        try {
            if(!File.Exists(SceneFile)) {
                var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                new GameObject("QF Warehouse").AddComponent<WarehouseViewer>();
                if(!EditorSceneManager.SaveScene(scene,SceneFile)) throw new IOException("Unable to save viewer scene");
            }
            PlayerSettings.productName="QF Warehouse";
            PlayerSettings.companyName="HyperBasket";
            PlayerSettings.defaultScreenWidth=1360; PlayerSettings.defaultScreenHeight=820;
            PlayerSettings.fullScreenMode=FullScreenMode.Windowed; PlayerSettings.resizableWindow=true;
            PlayerSettings.runInBackground=true;
            string target=Environment.GetEnvironmentVariable("QF_VIEWER_TARGET");
            var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes=new[]{SceneFile}, locationPathName=target,
                target=BuildTarget.StandaloneWindows64, options=BuildOptions.None
            });
            if(report.summary.result!=BuildResult.Succeeded) throw new Exception("Viewer build: "+report.summary.result);
            EditorApplication.Exit(0);
        } catch(Exception e) {Debug.LogException(e);EditorApplication.Exit(1);}
    }
}
