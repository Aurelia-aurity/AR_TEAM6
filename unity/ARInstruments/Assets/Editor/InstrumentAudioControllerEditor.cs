using UnityEditor;

[CustomEditor(typeof(InstrumentAudioController)), CanEditMultipleObjects]
internal sealed class InstrumentAudioControllerEditor : Editor
{
    private bool showAudioSources;

    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        using (new EditorGUI.DisabledScope(true))
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));
        EditorGUILayout.PropertyField(serializedObject.FindProperty("jangguProfile"));
        EditorGUILayout.PropertyField(serializedObject.FindProperty("bukProfile"));

        var settings = serializedObject.FindProperty("outputSettings");
        settings.isExpanded = EditorGUILayout.Foldout(settings.isExpanded, settings.displayName, true);
        if (settings.isExpanded)
        {
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.PropertyField(settings.FindPropertyRelative("outputMultiplier"));
                var limiterEnabled = settings.FindPropertyRelative("limiterEnabled");
                EditorGUILayout.PropertyField(limiterEnabled);
                using (new EditorGUI.DisabledScope(!limiterEnabled.hasMultipleDifferentValues && !limiterEnabled.boolValue))
                {
                    EditorGUILayout.PropertyField(settings.FindPropertyRelative("ceiling"));
                    EditorGUILayout.PropertyField(settings.FindPropertyRelative("releaseMs"));
                }
            }
        }

        EditorGUILayout.Space();
        showAudioSources = EditorGUILayout.Foldout(showAudioSources, "Audio Sources", true);
        if (showAudioSources)
        {
            using (new EditorGUI.IndentLevelScope())
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("primarySource"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("secondarySource"));
            }
        }
        serializedObject.ApplyModifiedProperties();
    }
}
