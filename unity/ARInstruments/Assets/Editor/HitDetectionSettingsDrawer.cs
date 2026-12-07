using UnityEditor;
using UnityEngine;

/// <summary>Draws scene-owned settings without changing their serialized names or units.</summary>
[CustomPropertyDrawer(typeof(HitDetectionSettings))]
internal sealed class HitDetectionSettingsDrawer : PropertyDrawer
{
    private static float Line => EditorGUIUtility.singleLineHeight;
    private static float Gap => EditorGUIUtility.standardVerticalSpacing;

    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
    {
        float y = Line + Gap;
        if (property.isExpanded) DrawContents(new Rect(0, y, 0, 0), property, false, out y);
        return y;
    }

    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
    {
        EditorGUI.BeginProperty(position, label, property);
        float previousLabelWidth = EditorGUIUtility.labelWidth;
        int previousIndent = EditorGUI.indentLevel;
        try
        {
            var heading = new Rect(position.x, position.y, position.width, Line);
            property.isExpanded = EditorGUI.Foldout(heading, property.isExpanded,
                new GUIContent("타격 판정 설정", "이 컴포넌트가 있는 씬에 저장됩니다. Play 중 변경은 종료하면 되돌아갑니다."), true);
            if (!property.isExpanded) return;
            EditorGUI.indentLevel++;
            EditorGUIUtility.labelWidth = Mathf.Min(210f, position.width * .62f);
            position.y += Line + Gap;
            DrawContents(position, property, true, out _);
        }
        finally
        {
            EditorGUIUtility.labelWidth = previousLabelWidth;
            EditorGUI.indentLevel = previousIndent;
            EditorGUI.EndProperty();
        }
    }

    private static void DrawContents(Rect area, SerializedProperty settings, bool draw, out float endY)
    {
        float y = area.y;
        Header("타격 감도");
        Field("minVelocityToTrigger", "타격 인정 최소 속도 (m/s)", "이 속도를 넘어야 타격으로 인정합니다. 중·강 소리의 기준 속도에는 영향을 주지 않습니다.");
        Field("mediumSoundSpeed", "중 소리 기준 속도 (m/s)", "인정된 타격이 이 속도 이상이면 중 소리를 선택합니다. 강 기준 미만에서는 이 속도보다 느리면 약 소리입니다.");
        Field("strongSoundSpeed", "강 소리 기준 속도 (m/s)", "인정된 타격이 이 속도 이상이면 강 소리를 선택합니다. 중 기준 이상으로 설정하세요. 같거나 더 낮으면 중 기준부터 강 소리가 선택됩니다.");
        Field("useSwingSpeedMagnitude", "전체 스윙 속도 사용", "켜면 전체 이동 속도로 타격 속도와 강도를 계산하고, 끄면 타격면 안쪽 방향 속도를 사용합니다.");
        Field("peakVelocityWindowMs", "피크 속도 유지 (ms)", "교차 직전의 최대 속도를 유지하는 시간입니다. 0이면 끕니다.");
        Header("연타 · 중복 타격 방지");
        Field("rearmDistance", "재타격 거리 (cm)", "다시 치기 위해 면 앞쪽으로 물러나야 하는 거리입니다. 늘리면 중복 타격이 줄어듭니다. 1 Unity 단위 = 1m 기준입니다.", 100f);
        Field("minHitIntervalMs", "최소 타격 간격 (ms)", "같은 채의 연속 타격 사이 최소 시간입니다. 0이면 시간 제한을 끕니다.");
        Header("추적 끊김 · 복구");
        Field("maxTrackingGapMs", "연속 추적 간격 (ms)", "샘플 간격이 이 값을 넘으면 아래 복구 조건으로 판정합니다.");
        Field("limitTrackingRecoveryWindow", "복구 시간 제한", "끄면 추적 복구 시간에 제한을 두지 않습니다.");
        var timeLimit = settings.FindPropertyRelative("limitTrackingRecoveryWindow");
        using (new EditorGUI.DisabledScope(!timeLimit.hasMultipleDifferentValues && !timeLimit.boolValue))
            Field("trackingRecoveryWindowMs", "복구 허용 시간 (ms)", "마지막 유효 샘플 이후 이 시간 안에서만 복구합니다. 0이면 복구를 끕니다.");
        Field("limitRecoveryDistance", "복구 거리 제한", "끄면 복구 시 이동 거리에 제한을 두지 않습니다.");
        var distanceLimit = settings.FindPropertyRelative("limitRecoveryDistance");
        using (new EditorGUI.DisabledScope(!distanceLimit.hasMultipleDifferentValues && !distanceLimit.boolValue))
            Field("maxRecoveryDistance", "복구 허용 거리 (cm)", "추적이 끊긴 동안 허용할 이동 거리입니다. 1 Unity 단위 = 1m 기준입니다.", 100f);
        Field("limitRecoverySpeed", "복구 속도 제한", "끄면 복구 시 이동 속도에 제한을 두지 않습니다.");
        var speedLimit = settings.FindPropertyRelative("limitRecoverySpeed");
        using (new EditorGUI.DisabledScope(!speedLimit.hasMultipleDifferentValues && !speedLimit.boolValue))
            Field("maxRecoverySpeed", "복구 최대 속도 (m/s)", "복구한 경로의 속도가 너무 빠르면 잘못된 추적으로 보고 건너뜁니다.");
        endY = y;

        void Header(string title)
        {
            y += Gap * 2;
            if (draw) EditorGUI.LabelField(new Rect(area.x, y, area.width, Line), title, EditorStyles.boldLabel);
            y += Line + Gap;
        }

        void Field(string name, string title, string tooltip, float displayScale = 1f)
        {
            var value = settings.FindPropertyRelative(name);
            if (draw)
            {
                var row = new Rect(area.x, y, area.width, Line);
                var content = new GUIContent(title, tooltip);
                if (displayScale == 1f)
                    EditorGUI.PropertyField(row, value, content);
                else
                {
                    EditorGUI.BeginProperty(row, content, value);
                    bool wasMixed = EditorGUI.showMixedValue;
                    EditorGUI.showMixedValue = value.hasMultipleDifferentValues;
                    EditorGUI.BeginChangeCheck();
                    float displayed = EditorGUI.FloatField(row, content, value.floatValue * displayScale);
                    if (EditorGUI.EndChangeCheck()) value.floatValue = Mathf.Max(0f, displayed / displayScale);
                    EditorGUI.showMixedValue = wasMixed;
                    EditorGUI.EndProperty();
                }
            }
            y += Line + Gap;
        }
    }
}
