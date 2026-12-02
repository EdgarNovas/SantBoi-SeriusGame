using System.Collections;
using System.Collections.Generic;
using Dialogo;
using UnityEngine;
using UnityEngine.UI;

public sealed class DialogueStoryDemo : MonoBehaviour
{
    private readonly struct FollowUp
    {
        public readonly DialogoNode Node;
        public readonly int EligibleAfter;

        public FollowUp(DialogoNode node, int eligibleAfter)
        {
            Node = node;
            EligibleAfter = eligibleAfter;
        }
    }

    private static readonly string[] ValueNames =
    {
        "Proactivitat", "Comunicació", "Participació", "Reconeixement", "Empatia", "Cura"
    };

    private const float BorderFlashPeriod = 0.05f;
    private const int BorderFlashCount = 4;
    private static readonly Color ReadingBorderColor = new Color32(231, 53, 65, 255);

    [Header("Cards")]
    [SerializeField] private DialoguesAssetMenu[] stories;
    [SerializeField] private CardData[] everydayCards;
    [SerializeField, Min(1)] private int cardsPerShift = 15;
    [SerializeField, Min(1)] private int cardsBetweenFollowUps = 2;
    [SerializeField] private Card card;
    [SerializeField, Min(0f)] private float minimumReadingTime = 0.8f;
    [SerializeField] private SpriteRenderer cardBorder;

    [Header("Values")]
    [SerializeField] private ValueTracker tracker;
    [SerializeField] private RectTransform[] valueBars;
    [SerializeField] private Text[] valueArrows;

    [Header("Helps")]
    [SerializeField] private Text counter;
    [SerializeField] private Text warning;
    [SerializeField] private Text preview;
    [SerializeField] private Text leftLabel;
    [SerializeField] private Text rightLabel;
    [SerializeField] private Button leftChoiceButton;
    [SerializeField] private Button rightChoiceButton;
    [SerializeField] private GameObject choices;
    [SerializeField] private GameObject shiftEnd;
    [SerializeField] private Text shiftTitle;
    [SerializeField] private Text shiftResult;
    [SerializeField] private Text reflection;

    [SerializeField] private Image timerCircle;

    private readonly List<FollowUp> followUps = new List<FollowUp>();
    private readonly int[] lowSince = new int[ValueNames.Length];
    private readonly int[] shiftValueChanges = new int[ValueNames.Length];
    private readonly int[] previousShiftValueChanges = new int[ValueNames.Length];
    private readonly Dictionary<string, int> priorityCounts = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
    private GameObject infographicVisual;
    private DialogoNode currentNode;
    private int storyIndex;
    private int everydayIndex;
    private int completed;
    private int storiesStarted;
    private int storiesContinued;
    private bool waitingForChoice;
    private bool requireReadingTime;
    private bool readingLocked;
    private double cardShownAt;
    private Coroutine readingBorderFlash;
    private Color normalBorderColor;
    private bool dealAfterExit;
    private bool criticalEnd;
    private bool previousShiftAvailable;
    private bool storyStartCard;
    private bool followUpCard;
    private bool showingDebrief;
    private CardData hardestCard;
    private string lastReflection;

    private void OnEnable()
    {
        card.OnChoiceMade += OnChoiceMade;
        card.OnExited += OnCardExited;
        card.Movement.OnDragProgress += PreviewChoice;
        card.Movement.CanConfirmChoice = CanConfirmChoice;
        normalBorderColor = cardBorder.color;
    }

    private void OnDisable()
    {
        if (card == null) return;
        card.OnChoiceMade -= OnChoiceMade;
        card.OnExited -= OnCardExited;
        card.Movement.OnDragProgress -= PreviewChoice;
        card.Movement.CanConfirmChoice = null;
        StopReadingBorderFlash();
    }

    private void Start() => StartShift();

    private void Update()
    {
        if (!readingLocked) return;

        double remaining = ReadingTimeRemaining;
        if (remaining <= 0d)
            SetReadingLock(false);
        else
            timerCircle.fillAmount = Mathf.Clamp01((float)(remaining / minimumReadingTime));
    }

    private double ReadingTimeRemaining => minimumReadingTime - (Time.unscaledTimeAsDouble - cardShownAt);

    private bool CanConfirmChoice()
    {
        if (!waitingForChoice) return false;
        if (ReadingTimeRemaining <= 0d) return true;

        requireReadingTime = true;
        SetReadingLock(true);
        return false;
    }

    private void SetReadingLock(bool locked)
    {
        readingLocked = locked;
        leftChoiceButton.interactable = !locked;
        rightChoiceButton.interactable = !locked;
        card.EnableCard(!locked);
        timerCircle.fillAmount = locked ? Mathf.Clamp01((float)(ReadingTimeRemaining / minimumReadingTime)) : 0f;
        PreviewChoice(0f);
    }

    private IEnumerator FlashReadingBorder()
    {
        double startedAt = Time.unscaledTimeAsDouble;
        for (int phase = 0; phase < BorderFlashCount * 2; phase++)
        {
            cardBorder.color = phase % 2 == 0 ? ReadingBorderColor : normalBorderColor;
            double phaseEndsAt = startedAt + (phase + 1) * (BorderFlashPeriod / 2f);
            do
            {
                yield return null;
            }
            while (Time.unscaledTimeAsDouble < phaseEndsAt);
        }

        readingBorderFlash = null;
    }

    private void StopReadingBorderFlash()
    {
        if (readingBorderFlash == null) return;
        StopCoroutine(readingBorderFlash);
        readingBorderFlash = null;
        cardBorder.color = normalBorderColor;
    }

    public void StartShift()
    {
        followUps.Clear();
        storyIndex = everydayIndex = completed = storiesStarted = storiesContinued = 0;
        criticalEnd = dealAfterExit = false;
        requireReadingTime = false;
        lastReflection = string.Empty;
        hardestCard = null;
        priorityCounts.Clear();
        if (infographicVisual != null) Destroy(infographicVisual);
        infographicVisual = null;
        shiftResult.gameObject.SetActive(true);
        for (int index = 0; index < lowSince.Length; index++) lowSince[index] = -1;
        for (int index = 0; index < shiftValueChanges.Length; index++) shiftValueChanges[index] = 0;
        warning.text = string.Empty;
        tracker.ResetAll();
        RefreshValues();
        shiftEnd.SetActive(false);
        reflection.gameObject.SetActive(false);
        DealNext();
    }

    public void ChooseLeft() => card.Movement.ChooseSide(CardChoice.Left);
    public void ChooseRight() => card.Movement.ChooseSide(CardChoice.Right);

    private void DealNext()
    {
        if (criticalEnd || completed >= cardsPerShift)
        {
            EndShift();
            return;
        }

        currentNode = null;
        int ready = completed >= 5
            ? followUps.FindIndex(followUp => followUp.EligibleAfter <= completed)
            : -1;
        followUpCard = ready >= 0;
        storyStartCard = false;
        if (ready >= 0)
        {
            currentNode = followUps[ready].Node;
            followUps.RemoveAt(ready);
        }
        else if (storyIndex < stories.Length)
        {
            currentNode = stories[storyIndex++].GetRootNode();
            storyStartCard = currentNode != null;
        }

        CardData data = currentNode != null ? currentNode.FollowingCard : null;
        bool storyCardAvailable = data != null;
        if (data == null && everydayIndex < everydayCards.Length) data = everydayCards[everydayIndex++];
        if (data == null)
        {
            EndShift();
            return;
        }
        storyStartCard &= storyCardAvailable;
        followUpCard &= storyCardAvailable;

        counter.text = $"{completed + 1} / {cardsPerShift}";
        leftLabel.text = $"←  {data.GetDecision(CardChoice.Left).Text}";
        rightLabel.text = $"{data.GetDecision(CardChoice.Right).Text}  →";
        choices.SetActive(true);
        waitingForChoice = true;
        StopReadingBorderFlash();
        card.ShowNext(data);
        cardShownAt = Time.unscaledTimeAsDouble;
        bool lockNewCard = requireReadingTime && minimumReadingTime > 0f;
        SetReadingLock(lockNewCard);
        if (lockNewCard)
            readingBorderFlash = StartCoroutine(FlashReadingBorder());
    }

    private void OnChoiceMade(Card chosenCard, CardChoice choice)
    {
        if (!waitingForChoice) return;
        waitingForChoice = false;
        choices.SetActive(false);
        PreviewChoice(0f);

        CardData chosenData = chosenCard.Data;
        CardDecision decision = chosenData.GetDecision(choice);
        tracker.Apply(decision.Effects);
        foreach (ValueEffect effect in decision.Effects)
            shiftValueChanges[(int)effect.Value] += effect.Amount;
        string priority = choice == CardChoice.Left
            ? chosenData.LeftPriorityLabel
            : chosenData.RightPriorityLabel;
        if (chosenData.Axis != DecisionAxis.None && !string.IsNullOrWhiteSpace(priority))
        {
            string normalizedPriority = priority.Trim();
            priorityCounts.TryGetValue(normalizedPriority, out int count);
            priorityCounts[normalizedPriority] = count + 1;
        }

        if (storyStartCard) storiesStarted++;
        if (followUpCard) storiesContinued++;
        if (hardestCard == null || chosenData.Difficulty > hardestCard.Difficulty) hardestCard = chosenData;
        completed++;
        RefreshValues();
        UpdateWarning();

        if (currentNode != null)
        {
            lastReflection = chosenData.Debrief;
            DialogoNode destination = currentNode.GetCardDestination(choice);
            if (destination != null) followUps.Add(new FollowUp(destination, completed + cardsBetweenFollowUps));
        }
    }

    private void OnCardExited(Card _) => dealAfterExit = true;

    private void LateUpdate()
    {
        if (!dealAfterExit) return;
        dealAfterExit = false;
        DealNext();
    }

    private void PreviewChoice(float progress)
    {
        foreach (Text arrow in valueArrows) arrow.text = string.Empty;
        preview.text = readingLocked ? "Lee la carta" : string.Empty;
        if (readingLocked || !waitingForChoice || Mathf.Abs(progress) < 0.08f) return;

        bool isLeft = progress < 0f;
        CardDecision decision = card.Data.GetDecision(isLeft ? CardChoice.Left : CardChoice.Right);
        preview.text = isLeft ? $"←  {decision.Text}" : $"{decision.Text}  →";
        foreach (ValueEffect effect in decision.Effects)
        {
            Text arrow = valueArrows[(int)effect.Value];
            bool increases = effect.Amount > 0;
            arrow.text = increases ? "▲" : "▼";
            arrow.color = increases ? new Color32(119, 221, 188, 255) : new Color32(255, 174, 125, 255);
            arrow.resizeTextForBestFit = false;
            arrow.fontSize = Mathf.Abs(effect.Amount) >= 20 ? 21 : Mathf.Abs(effect.Amount) >= 10 ? 17 : 14;
        }
    }

    private void RefreshValues()
    {
        for (int index = 0; index < valueBars.Length; index++)
            valueBars[index].anchorMax = new Vector2(tracker.Get((Values)index) / 100f, 1f);
    }

    private void UpdateWarning()
    {
        warning.text = string.Empty;
        int fewestRemaining = 3;
        for (int index = 0; index < lowSince.Length; index++)
        {
            if (tracker.Get((Values)index) >= 10)
            {
                lowSince[index] = -1;
                continue;
            }
            if (lowSince[index] < 0) lowSince[index] = completed;
            int remaining = 2 - (completed - lowSince[index]);
            if (remaining == 0) criticalEnd = true;
            if (remaining > 0 && remaining < fewestRemaining)
            {
                fewestRemaining = remaining;
                warning.text = $"{ValueNames[index]} en riesgo · {remaining} {(remaining == 1 ? "carta" : "cartas")}";
            }
        }
    }

    private void EndShift()
    {
        waitingForChoice = false;
        SetReadingLock(false);
        StopReadingBorderFlash();
        card.gameObject.SetActive(false);
        choices.SetActive(false);
        warning.text = string.Empty;
        if (shiftTitle != null)
        {
            shiftTitle.text = "Infografía de la jornada";
            shiftTitle.resizeTextForBestFit = true;
            shiftTitle.resizeTextMinSize = 22;
            shiftTitle.resizeTextMaxSize = 28;
        }
        shiftResult.gameObject.SetActive(false);
        BuildInfographicVisual();
        reflection.gameObject.SetActive(false);
        SetActionButton("Ver el debrief", ShowDebrief);
        shiftEnd.SetActive(true);
    }

    private void BuildInfographicVisual()
    {
        if (infographicVisual != null) Destroy(infographicVisual);
        infographicVisual = new GameObject("Infografía", typeof(RectTransform));
        RectTransform root = infographicVisual.GetComponent<RectTransform>();
        root.SetParent(shiftEnd.transform, false);
        SetTopLeftRect(root, 30f, 70f, 396f, 280f);

        CreateInfoText(root.transform, $"<b>{completed}</b> dilemas resueltos · <b>{storiesStarted}</b> historias empezadas · <b>{storiesContinued}</b> continuadas", 0f, 0f, 396f, 28f, 13, TextAnchor.MiddleLeft);
        CreateInfoText(root.transform, "Qué ha reforzado y qué ha descuidado", 0f, 30f, 396f, 16f, 13, TextAnchor.MiddleLeft, FontStyle.Bold);

        int maxMagnitude = 1;
        foreach (int amount in shiftValueChanges) maxMagnitude = Mathf.Max(maxMagnitude, Mathf.Abs(amount));
        for (int index = 0; index < shiftValueChanges.Length; index++)
            CreateValueBarRow(root.transform, index, 48f + index * 15f, maxMagnitude);

        CreateInfoText(root.transform, "Tipo de decisiones", 0f, 140f, 396f, 15f, 13, TextAnchor.MiddleLeft, FontStyle.Bold);
        CreateAxisBarRow(root.transform, 157f, "Persona", CountPriority("Persona"), "Procedimiento", CountPriority("Procedimiento"));
        CreateAxisBarRow(root.transform, 191f, "Equipo", CountPriority("Equipo"), "Ciudadanía", CountPriority("Ciudadanía"));
        CreateInfoText(root.transform, "Respecto a la jornada anterior", 0f, 225f, 396f, 15f, 13, TextAnchor.MiddleLeft, FontStyle.Bold);
        CreateInfoText(root.transform, BuildComparisonText(), 0f, 241f, 396f, 37f, 12, TextAnchor.UpperLeft);
    }

    private void CreateValueBarRow(Transform parent, int index, float y, int maxMagnitude)
    {
        const float trackX = 121f;
        const float trackWidth = 184f;
        const float centerX = trackX + trackWidth * 0.5f;
        const float halfWidth = trackWidth * 0.5f - 3f;
        int amount = shiftValueChanges[index];
        CreateInfoText(parent, ValueNames[index], 0f, y, 116f, 15f, 12, TextAnchor.MiddleLeft);
        CreateInfoImage(parent, trackX, y + 4f, trackWidth, 8f, new Color32(223, 225, 228, 255));
        CreateInfoImage(parent, centerX - 1f, y + 2f, 2f, 12f, new Color32(65, 69, 75, 255));
        if (amount != 0)
        {
            float width = halfWidth * Mathf.Abs(amount) / maxMagnitude;
            float x = amount > 0 ? centerX : centerX - width;
            Color32 color = amount > 0 ? new Color32(67, 139, 250, 255) : new Color32(143, 145, 149, 255);
            CreateInfoImage(parent, x, y + 4f, width, 8f, color);
        }
        CreateInfoText(parent, amount > 0 ? "+" + amount : amount.ToString(), 312f, y, 76f, 15f, 12, TextAnchor.MiddleLeft, FontStyle.Bold);
    }

    private void CreateAxisBarRow(Transform parent, float y, string leftName, int leftCount, string rightName, int rightCount)
    {
        CreateInfoText(parent, $"{leftName} · {leftCount}", 0f, y, 190f, 14f, 11, TextAnchor.MiddleLeft);
        CreateInfoText(parent, $"{rightName} · {rightCount}", 206f, y, 190f, 14f, 11, TextAnchor.MiddleRight);
        float leftWidth = leftCount + rightCount > 0 ? 396f * leftCount / (leftCount + rightCount) : 0f;
        CreateInfoImage(parent, 0f, y + 16f, 396f, 8f, new Color32(143, 145, 149, 255));
        if (leftWidth > 0f)
            CreateInfoImage(parent, 0f, y + 16f, leftWidth, 8f, new Color32(67, 139, 250, 255));
    }

    private int CountPriority(string label)
    {
        return priorityCounts.TryGetValue(label, out int count) ? count : 0;
    }

    private string BuildComparisonText()
    {
        if (!previousShiftAvailable) return "Primera jornada: aún no hay comparación.";
        List<string> changes = new List<string>();
        for (int index = 0; index < shiftValueChanges.Length; index++)
        {
            int difference = shiftValueChanges[index] - previousShiftValueChanges[index];
            if (difference != 0) changes.Add($"{ValueNames[index]} {(difference > 0 ? "sube" : "baja")}");
        }
        return changes.Count == 0 ? "Los valores se mantienen." : string.Join(" · ", changes);
    }

    private Text CreateInfoText(Transform parent, string value, float x, float y, float width, float height, int fontSize, TextAnchor alignment, FontStyle style = FontStyle.Normal)
    {
        GameObject item = new GameObject("Texto de infografía", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        item.transform.SetParent(parent, false);
        SetTopLeftRect(item.GetComponent<RectTransform>(), x, y, width, height);
        Text label = item.GetComponent<Text>();
        label.font = shiftResult.font;
        label.text = value;
        label.fontSize = fontSize;
        label.fontStyle = style;
        label.alignment = alignment;
        label.color = new Color32(37, 49, 54, 255);
        label.supportRichText = true;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.raycastTarget = false;
        return label;
    }

    private void CreateInfoImage(Transform parent, float x, float y, float width, float height, Color color)
    {
        GameObject item = new GameObject("Barra de infografía", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        item.transform.SetParent(parent, false);
        SetTopLeftRect(item.GetComponent<RectTransform>(), x, y, width, height);
        Image image = item.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
    }

    private static void SetTopLeftRect(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private void ShowDebrief()
    {
        if (!showingDebrief)
        {
            showingDebrief = true;
            if (shiftTitle != null) shiftTitle.text = "Debrief con Cubètic";
            if (infographicVisual != null) infographicVisual.SetActive(false);
            shiftResult.gameObject.SetActive(true);
            shiftResult.supportRichText = true;
            shiftResult.text = "<b>DEBRIEF · Cubètic</b>\n\n" +
                (hardestCard != null && !string.IsNullOrEmpty(hardestCard.Debrief)
                    ? hardestCard.Debrief
                    : lastReflection);
            shiftResult.rectTransform.anchoredPosition = new Vector2(30f, -70f);
            shiftResult.rectTransform.sizeDelta = new Vector2(396f, 145f);
            reflection.text = "¿Qué ha priorizado el Ajuntament?\n¿A quién ha afectado esta decisión?\n¿Qué pasaría si el Ajuntament hiciera esto siempre?";
            reflection.alignment = TextAnchor.UpperLeft;
            reflection.fontSize = 17;
            reflection.resizeTextForBestFit = true;
            reflection.resizeTextMinSize = 14;
            reflection.resizeTextMaxSize = 17;
            reflection.rectTransform.anchoredPosition = new Vector2(30f, -220f);
            reflection.rectTransform.sizeDelta = new Vector2(396f, 90f);
            reflection.gameObject.SetActive(true);
            SetActionButton("Nueva jornada", StartNextShift);
            return;
        }
        StartNextShift();
    }

    private void StartNextShift()
    {
        for (int index = 0; index < shiftValueChanges.Length; index++)
            previousShiftValueChanges[index] = shiftValueChanges[index];
        previousShiftAvailable = true;
        showingDebrief = false;
        StartShift();
    }

    private void SetActionButton(string label, UnityEngine.Events.UnityAction action)
    {
        Button actionButton = shiftEnd.GetComponentInChildren<Button>(true);
        if (actionButton == null) return;
        actionButton.onClick.RemoveAllListeners();
        actionButton.onClick.AddListener(action);
        Text buttonLabel = actionButton.GetComponentInChildren<Text>(true);
        if (buttonLabel != null) buttonLabel.text = label;
        RectTransform buttonRect = actionButton.GetComponent<RectTransform>();
        buttonRect.anchoredPosition = new Vector2(30f, -360f);
    }
}
