using UnityEditor;

[CustomEditor(typeof(InstrumentAudioController)), CanEditMultipleObjects]
internal sealed class InstrumentAudioControllerEditor : Editor
{
    private bool showAudioSources;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        EditorGUILayout.Space();
        showAudioSources = EditorGUILayout.Foldout(showAudioSources, "Audio Sources", true);
        if (!showAudioSources) return;

        using (new EditorGUI.IndentLevelScope())
        using (new EditorGUI.DisabledScope(true))
        {
            EditorGUILayout.PropertyField(serializedObject.FindProperty("primarySource"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("secondarySource"));
        }
    }
}
