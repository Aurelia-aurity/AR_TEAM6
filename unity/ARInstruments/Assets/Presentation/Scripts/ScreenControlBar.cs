using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>Compact screen-space controls, independent of camera mirroring and debug overlays.</summary>
[DisallowMultipleComponent]
public sealed class ScreenControlBar : MonoBehaviour
{
    [SerializeField] private Font koreanFont;
    [SerializeField, Min(1)] private float requestTimeoutSeconds = 15;
    public ScreenControlState State { get; } = new ScreenControlState();
    private static readonly string[] Instruments = { "장구", "북", "징", "꽹과리" };
    private RectTransform root;
    private RectTransform hitPanel;
    private DrumHeadIndicator headB, headA;
    private Text hitLabel;
    private static readonly string[] StrengthLabels = { "강", "중", "약" };
    private GameObject menu;
    private GameObject developmentNotice;
    private Text developmentNoticeLabel;
    private Button developmentNoticeConfirm;
    private Button runButton;
    private Text runLabel, instrumentLabel, modeLabel, messageLabel;
    private Button instrumentButton;
    private LiveMarkerAxes placement;
    private Button placementButton;
    private Text placementLabel;

    internal void BindPlacement(LiveMarkerAxes axes)
    {
        placement = axes;
        if (placementButton != null) return;
        placementButton = MakeButton("ConfirmPlacement", runButton.transform.parent, "배치 확정",
            new Vector2(252, 12), new Vector2(128, 40), out placementLabel);
        placementButton.interactable = false;
        placementButton.onClick.AddListener(() => placement.TogglePlacement());
    }
    private Font ownedFont;
    private float pendingSince;
    private bool wasPending;
    private GameObject ownedEventSystem;
    private readonly Color textColor = new Color32(233, 240, 247, 255);

    private void Awake()
    {
        if (koreanFont == null)
        {
            ownedFont = Font.CreateDynamicFontFromOSFont(
                new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Arial" }, 16);
            koreanFont = ownedFont;
        }
        Build();
        Refresh();
    }

    private void OnEnable()
    {
        State.Changed += Refresh;
        GameEventBus.OnHitSoundPlayed += ShowHit;
        GameEventBus.OnInstrumentSelected += ClearHitOnSelection;
        GameEventBus.OnSessionRunningChanged += ClearHitOnStop;
        if (root != null) root.gameObject.SetActive(true);
        Refresh();
    }

    private void OnDisable()
    {
        State.CancelPending("화면이 닫혀 요청 대기를 종료했습니다.");
        State.Changed -= Refresh;
        GameEventBus.OnHitSoundPlayed -= ShowHit;
        GameEventBus.OnInstrumentSelected -= ClearHitOnSelection;
        GameEventBus.OnSessionRunningChanged -= ClearHitOnStop;
        ClearHit();
        if (menu != null) menu.SetActive(false);
        if (developmentNotice != null) developmentNotice.SetActive(false);
        if (root != null) root.gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        if (ownedFont != null) Destroy(ownedFont);
        if (ownedEventSystem != null) Destroy(ownedEventSystem);
    }

    private void Update()
    {
        // Respect display cutouts and the system navigation area.
        if (placementButton != null)
        {
            placementButton.interactable = placement != null && (placement.PlacementConfirmed || placement.CanConfirm);
            placementLabel.text = placement != null && placement.PlacementConfirmed ? "다시 배치" : "배치 확정";
        }
        Rect safe = Screen.safeArea;
        if (Screen.width > 0 && Screen.height > 0)
        {
            root.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
            root.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
        }
        if (State.IsPending && Time.unscaledTime - pendingSince >= requestTimeoutSeconds)
            State.CancelPending("응답 시간이 초과되었습니다. 상태를 확인한 뒤 다시 시도해 주세요.");
    }

    private void Refresh()
    {
        if (runLabel == null) return;
        if (State.IsPending && !wasPending) pendingSince = Time.unscaledTime;
        wasPending = State.IsPending;
        runLabel.text = State.IsPending ? (State.IsRunning ? "정지 중…" : "시작 중…")
            : State.IsRunning ? "정지" : "실행";
        runButton.interactable = !State.IsPending;
        instrumentButton.interactable = !State.IsPending;
        instrumentLabel.text = Instruments[(int)State.Instrument] + "  ▴";
        modeLabel.text = State.Mode == ScreenMode.User ? "사용자 모드" : "관리자 모드";
        messageLabel.text = State.Message;
        if (State.IsPending) menu.SetActive(false);
    }

    private void Build()
    {
        bool isNestedCanvas = GetComponentInParent<Canvas>() != null;
        RectTransform canvasRect = Rect("ScreenControls", transform);
        if (isNestedCanvas)
            Stretch(canvasRect);
        var canvas = canvasRect.gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 100;
        if (!isNestedCanvas)
        {
            var scaler = canvasRect.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        }
        canvasRect.gameObject.AddComponent<GraphicRaycaster>();
        root = Rect("SafeArea", canvasRect);
        Stretch(root);
        hitPanel = Rect("LastHit", root);
        hitPanel.anchorMin = hitPanel.anchorMax = hitPanel.pivot = Vector2.up;
        hitPanel.anchoredPosition = new Vector2(16, -16);
        hitPanel.sizeDelta = new Vector2(152, 122);
        Image hitBackground = hitPanel.gameObject.AddComponent<Image>();
        hitBackground.color = new Color32(18, 27, 39, 228);
        hitBackground.raycastTarget = false;
        headB = BuildHeadIndicator("B", -35);
        headA = BuildHeadIndicator("A", 35);
        RectTransform hitText = Rect("Label", hitPanel);
        hitText.anchoredPosition = new Vector2(0, -43);
        hitText.sizeDelta = new Vector2(144, 30);
        hitLabel = Label(hitText, "", 20);

        RectTransform bar = Rect("BottomBar", root);
        bar.anchorMin = Vector2.zero;
        bar.anchorMax = new Vector2(1, 0);
        bar.pivot = new Vector2(.5f, 0);
        bar.sizeDelta = new Vector2(0, 64);
        bar.gameObject.AddComponent<Image>().color = new Color32(18, 27, 39, 248);
        runButton = MakeButton("RunStop", bar, "실행", new Vector2(16, 12), new Vector2(88, 40), out runLabel);
        runButton.image.color = new Color32(34, 113, 110, 255);
        runButton.onClick.AddListener(State.ToggleRun);
        instrumentButton = MakeButton("Instrument", bar, "장구  ▴", new Vector2(114, 12), new Vector2(128, 40), out instrumentLabel);
        Button mode = MakeButton("Mode", bar, "사용자 모드", new Vector2(-16, 12), new Vector2(144, 40), out modeLabel);
        var modeRect = (RectTransform)mode.transform;
        modeRect.anchorMin = modeRect.anchorMax = new Vector2(1, 0);
        modeRect.pivot = new Vector2(1, 0);
        mode.onClick.AddListener(() => { menu.SetActive(false); State.ToggleMode(); });

        RectTransform message = Rect("Status", root);
        message.anchorMin = Vector2.zero;
        message.anchorMax = new Vector2(1, 0);
        message.pivot = new Vector2(.5f, 0);
        message.anchoredPosition = new Vector2(0, 72);
        message.sizeDelta = new Vector2(-32, 28);
        messageLabel = Label(message, "", 14);
        messageLabel.alignment = TextAnchor.MiddleRight;

        // Full-screen transparent blocker closes the upward menu on outside click.
        RectTransform popup = Rect("InstrumentPopup", root);
        Stretch(popup);
        menu = popup.gameObject;
        Image blocker = popup.gameObject.AddComponent<Image>();
        blocker.color = Color.clear;
        Button dismiss = popup.gameObject.AddComponent<Button>();
        dismiss.targetGraphic = blocker;
        dismiss.transition = Selectable.Transition.None;
        dismiss.onClick.AddListener(CloseMenu);
        RectTransform panel = Rect("Options", popup);
        panel.anchorMin = panel.anchorMax = Vector2.zero;
        panel.pivot = Vector2.zero;
        panel.anchoredPosition = new Vector2(114, 70);
        panel.sizeDelta = new Vector2(156, 184);
        panel.gameObject.AddComponent<Image>().color = new Color32(25, 37, 53, 255);
        for (int i = 0; i < Instruments.Length; i++)
        {
            ScreenInstrument instrument = (ScreenInstrument)i;
            Button option = MakeButton(Instruments[i], panel, Instruments[i],
                new Vector2(6, 138 - i * 44), new Vector2(144, 40), out _);
            option.onClick.AddListener(() => SelectMenuInstrument(instrument));
        }
        instrumentButton.onClick.AddListener(() =>
        {
            menu.SetActive(!menu.activeSelf);
            if (menu.activeSelf)
                EventSystem.current?.SetSelectedGameObject(panel.GetChild((int)State.Instrument).gameObject);
        });
        menu.SetActive(false);
        BuildDevelopmentNotice();
        if (FindFirstObjectByType<EventSystem>() == null)
        {
            ownedEventSystem = new GameObject("ScreenControlsEventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
        }
    }

    private DrumHeadIndicator BuildHeadIndicator(string side, float x)
    {
        RectTransform disk = Rect("Head" + side, hitPanel);
        disk.sizeDelta = new Vector2(54, 54);
        disk.anchoredPosition = new Vector2(x, 25);
        var indicator = disk.gameObject.AddComponent<DrumHeadIndicator>();
        indicator.raycastTarget = false;
        RectTransform caption = Rect("HeadLabel", disk);
        caption.sizeDelta = new Vector2(60, 24);
        caption.anchoredPosition = new Vector2(0, -39);
        Label(caption, side + "면", 16);
        return indicator;
    }

    private void ShowHit(string region, int strength)
    {
        var (head, inner, syllable) = region switch
        {
            "janggu_head_a_inner" => (headA, true, "덕"),
            "janggu_head_a_outer" => (headA, false, "더"),
            "janggu_head_b_inner" => (headB, true, "쿵"),
            "janggu_head_b_outer" => (headB, false, "구"),
            "buk_head_a_inner" => (headA, true, "둥"),
            "buk_head_a_outer" => (headA, false, "두"),
            "buk_head_b_inner" => (headB, true, "둥"),
            "buk_head_b_outer" => (headB, false, "두"),
            _ => (null, false, (string)null)
        };
        if (head == null || strength < 0 || strength >= StrengthLabels.Length) return;
        head.Flash(inner);
        hitLabel.text = $"{syllable} · {StrengthLabels[strength]}";
    }

    private void ClearHit()
    {
        headA.Clear();
        headB.Clear();
        hitLabel.text = "";
    }

    private void ClearHitOnSelection(InstrumentType _) => ClearHit();

    private void ClearHitOnStop(bool running)
    {
        if (!running) ClearHit();
    }

    private void BuildDevelopmentNotice()
    {
        RectTransform overlay = Rect("InstrumentDevelopmentNotice", root);
        Stretch(overlay);
        developmentNotice = overlay.gameObject;
        overlay.gameObject.AddComponent<Image>().color = new Color32(0, 0, 0, 160);

        RectTransform panel = Rect("Panel", overlay);
        panel.sizeDelta = new Vector2(288, 120);
        panel.gameObject.AddComponent<Image>().color = new Color32(25, 37, 53, 255);
        RectTransform message = Rect("Message", panel);
        Stretch(message);
        message.offsetMin = new Vector2(12, 52);
        message.offsetMax = new Vector2(-12, -8);
        developmentNoticeLabel = Label(message, "", 18);

        developmentNoticeConfirm = MakeButton("Confirm", panel, "확인",
            new Vector2(100, 12), new Vector2(88, 40), out _);
        developmentNoticeConfirm.navigation = new Navigation { mode = Navigation.Mode.None };
        developmentNoticeConfirm.onClick.AddListener(() =>
        {
            developmentNotice.SetActive(false);
            EventSystem.current?.SetSelectedGameObject(instrumentButton.gameObject);
        });
        developmentNotice.SetActive(false);
    }

    private void SelectMenuInstrument(ScreenInstrument instrument)
    {
        CloseMenu();
        switch (instrument)
        {
            case ScreenInstrument.Janggu:
            case ScreenInstrument.Buk:
                State.SelectInstrument(instrument);
                return;
            case ScreenInstrument.Jing:
                developmentNoticeLabel.text = "징은 개발 중입니다";
                break;
            case ScreenInstrument.Kkwaenggwari:
                developmentNoticeLabel.text = "꽹과리는 개발 중입니다";
                break;
            default:
                return;
        }
        developmentNotice.SetActive(true);
        EventSystem.current?.SetSelectedGameObject(developmentNoticeConfirm.gameObject);
    }

    private void CloseMenu()
    {
        menu.SetActive(false);
        EventSystem.current?.SetSelectedGameObject(instrumentButton.gameObject);
    }

    private Button MakeButton(string name, Transform parent, string title, Vector2 position, Vector2 size, out Text label)
    {
        RectTransform rect = Rect(name, parent);
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = new Color32(42, 57, 76, 255);
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        RectTransform text = Rect("Label", rect);
        Stretch(text);
        label = Label(text, title, 16);
        return button;
    }

    private Text Label(RectTransform rect, string title, int size)
    {
        Text label = rect.gameObject.AddComponent<Text>();
        label.font = koreanFont;
        label.fontSize = size;
        label.color = textColor;
        label.text = title;
        label.alignment = TextAnchor.MiddleCenter;
        label.raycastTarget = false;
        return label;
    }

    internal static ScreenControlBar Resolve(Component host, ScreenControlBar explicitBar)
    {
        if (explicitBar != null)
            return explicitBar;
        if (host != null)
        {
            ScreenControlBar local = host.GetComponentInParent<ScreenControlBar>();
            if (local != null)
                return local;
        }
        return FindFirstObjectByType<ScreenControlBar>(FindObjectsInactive.Include);
    }

    private static RectTransform Rect(string name, Transform parent)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }
}
