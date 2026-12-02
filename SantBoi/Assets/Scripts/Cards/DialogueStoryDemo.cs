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
        public readonly string StoryName;

        public FollowUp(DialogoNode node, int eligibleAfter, string storyName)
        {
            Node = node;
            EligibleAfter = eligibleAfter;
            StoryName = storyName;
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
    [SerializeField, Min(1)] private int journeysPerPath = 3;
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
    [SerializeField] private Sprite townHallSprite;

    [SerializeField] private Image timerCircle;

    private readonly List<FollowUp> followUps = new List<FollowUp>();
    private readonly int[] lowSince = new int[ValueNames.Length];
    private readonly int[] shiftValueChanges = new int[ValueNames.Length];
    private readonly int[] previousShiftValueChanges = new int[ValueNames.Length];
    private readonly Dictionary<string, int> priorityCounts = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> journeyPriorityCounts = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
    private readonly int[] journeyValueChanges = new int[ValueNames.Length];
    private readonly int[] pathInitialValues = new int[ValueNames.Length];
    private readonly List<string> journeyShiftSummaries = new List<string>();
    private readonly HashSet<string> journeyStoryNames = new HashSet<string>();
    private GameObject infographicVisual;
    private GameObject outcomeVisual;
    private GameObject journeyFinalVisual;
    private Text outcomeStateLabel;
    private Text outcomeSummaryLabel;
    private InputField commitmentInput;
    private DialogoNode currentNode;
    private int storyIndex;
    private int everydayIndex;
    private int completed;
    private int storiesStarted;
    private int storiesContinued;
    private int completedShifts;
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
    private bool journeyStarted;
    private bool shiftEnded;
    private int shiftStartState;
    private int pathInitialState;
    private bool shiftStartNeglected;
    private CardData hardestCard;
    private CardChoice hardestChoice;
    private string currentStoryName;
    private string voluntaryCommitment = string.Empty;
    private string lastReflection;

    private GameObject finalPanel;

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
        StopAllCoroutines();
        shiftEnded = false;
        followUps.Clear();
        storyIndex = everydayIndex = completed = storiesStarted = storiesContinued = 0;
        criticalEnd = dealAfterExit = false;
        requireReadingTime = false;
        lastReflection = string.Empty;
        currentStoryName = null;
        hardestCard = null;
        hardestChoice = CardChoice.Left;
        priorityCounts.Clear();
        if (infographicVisual != null) Destroy(infographicVisual);
        if (outcomeVisual != null) Destroy(outcomeVisual);
        if (journeyFinalVisual != null) Destroy(journeyFinalVisual);
        infographicVisual = null;
        outcomeVisual = null;
        journeyFinalVisual = null;
        outcomeStateLabel = null;
        outcomeSummaryLabel = null;
        commitmentInput = null;
        shiftResult.gameObject.SetActive(true);
        for (int index = 0; index < lowSince.Length; index++) lowSince[index] = -1;
        for (int index = 0; index < shiftValueChanges.Length; index++) shiftValueChanges[index] = 0;
        warning.text = string.Empty;

        // Cada jornada es un ejercicio independiente; el recorrido conserva sus
        // sumas en journeyValueChanges, pero las barras vuelven al valor base.
        tracker.ResetAll();
        if (!journeyStarted)
        {
            journeyStarted = true;
            completedShifts = 0;
            journeyPriorityCounts.Clear();
            journeyShiftSummaries.Clear();
            journeyStoryNames.Clear();
            for (int index = 0; index < journeyValueChanges.Length; index++) journeyValueChanges[index] = 0;
            for (int index = 0; index < pathInitialValues.Length; index++) pathInitialValues[index] = tracker.Get((Values)index);
            pathInitialState = GetOutcomeState(GetAverageValue(), AreAllValuesNeglected());
        }
        shiftStartNeglected = AreAllValuesNeglected();
        shiftStartState = GetOutcomeState(GetAverageValue(), shiftStartNeglected);
        RefreshValues();
        shiftEnd.SetActive(false);
        reflection.gameObject.SetActive(false);
        card.gameObject.SetActive(true);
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
        currentStoryName = null;
        int ready = completed >= 5
            ? followUps.FindIndex(followUp => followUp.EligibleAfter <= completed)
            : -1;
        followUpCard = ready >= 0;
        storyStartCard = false;
        if (ready >= 0)
        {
            currentNode = followUps[ready].Node;
            currentStoryName = followUps[ready].StoryName;
            followUps.RemoveAt(ready);
        }
        else if (storyIndex < stories.Length)
        {
            DialoguesAssetMenu story = stories[storyIndex++];
            currentNode = story.GetRootNode();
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
        if (storyCardAvailable && currentStoryName == null)
            currentStoryName = data.Character != null ? data.Character.DisplayName : data.Id;
        if (storyCardAvailable && !string.IsNullOrEmpty(currentStoryName))
            journeyStoryNames.Add(currentStoryName);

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
        if (hardestCard == null || chosenData.Difficulty > hardestCard.Difficulty)
        {
            hardestCard = chosenData;
            hardestChoice = choice;
        }
        completed++;
        RefreshValues();
        UpdateWarning();

        if (currentNode != null)
        {
            lastReflection = chosenData.Debrief;
            DialogoNode destination = currentNode.GetCardDestination(choice);
            if (destination != null) followUps.Add(new FollowUp(destination, completed + cardsBetweenFollowUps, currentStoryName));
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
        if (shiftEnded) return;
        shiftEnded = true;
        ArchiveShift();
        waitingForChoice = false;
        SetReadingLock(false);
        StopReadingBorderFlash();
        card.gameObject.SetActive(false);
        choices.SetActive(false);
        warning.text = string.Empty;
        ConfigureEndPanel(520f, -230f);
        if (shiftTitle != null) SetTitle("Cómo queda el Ajuntament");
        shiftResult.gameObject.SetActive(false);
        BuildOutcomeVisual();
        reflection.gameObject.SetActive(false);
        SetActionButton("Ver la infografía", ShowInfographic, -450f);
        shiftEnd.SetActive(true);
    }

    private void ArchiveShift()
    {
        completedShifts++;
        for (int index = 0; index < journeyValueChanges.Length; index++)
            journeyValueChanges[index] += shiftValueChanges[index];
        foreach (KeyValuePair<string, int> pair in priorityCounts)
        {
            journeyPriorityCounts.TryGetValue(pair.Key, out int currentCount);
            journeyPriorityCounts[pair.Key] = currentCount + pair.Value;
        }

        string shiftSummary = $"J{completedShifts}: {completed} dilemas · {storiesStarted} iniciadas · {storiesContinued} continuadas" +
            $" · P/P {CountPriority("Persona")}/{CountPriority("Procedimiento")}" +
            $" · E/C {CountPriority("Equipo")}/{CountPriority("Ciudadanía")}";
        journeyShiftSummaries.Add(shiftSummary);
    }

    private void BuildOutcomeVisual()
    {
        outcomeVisual = new GameObject("Estado final del Ajuntament", typeof(RectTransform));
        RectTransform root = outcomeVisual.GetComponent<RectTransform>();
        root.SetParent(shiftEnd.transform, false);
        SetTopLeftRect(root, 30f, 86f, 396f, 360f);

        GameObject imageObject = new GameObject("Ajuntament y plaça", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        imageObject.transform.SetParent(root, false);
        RectTransform imageRect = imageObject.GetComponent<RectTransform>();
        SetTopLeftRect(imageRect, 22.9f, 0f, 357.9205f, 237f);
        Image townHallImage = imageObject.GetComponent<Image>();
        townHallImage.sprite = townHallSprite;
        townHallImage.preserveAspect = true;
        townHallImage.raycastTarget = false;

        int initialState = shiftStartState;
        int finalState = GetOutcomeState(GetAverageValue(), AreAllValuesNeglected());
        townHallImage.color = GetOutcomeTint(initialState);
        outcomeStateLabel = CreateInfoText(root.transform, "Al empezar · " + GetOutcomeStateName(initialState), 0f, 243f, 396f, 23f, 14, TextAnchor.MiddleCenter, FontStyle.Bold);
        outcomeSummaryLabel = CreateInfoText(root.transform, BuildInstitutionSummary(), 5f, 271f, 386f, 82f, 16, TextAnchor.UpperCenter);

        Button actionButton = shiftEnd.GetComponentInChildren<Button>(true);
        if (actionButton != null) actionButton.interactable = false;
        StartCoroutine(AnimateOutcome(townHallImage, initialState, finalState, actionButton));
    }

    private IEnumerator AnimateOutcome(Image image, int initialState, int finalState, Button actionButton)
    {
        const float duration = 1.25f;
        float elapsed = 0f;
        Color startTint = GetOutcomeTint(initialState);
        Color endTint = GetOutcomeTint(finalState);
        Vector3 startScale = Vector3.one * 0.97f;
        image.rectTransform.localScale = startScale;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
            image.color = Color.Lerp(startTint, endTint, t);
            image.rectTransform.localScale = Vector3.Lerp(startScale, Vector3.one, t);
            yield return null;
        }

        image.color = endTint;
        image.rectTransform.localScale = Vector3.one;
        if (outcomeStateLabel != null) outcomeStateLabel.text = "Así queda · " + GetOutcomeStateName(finalState);
        if (actionButton != null) actionButton.interactable = true;
    }

    private void ShowInfographic()
    {
        if (outcomeVisual != null) outcomeVisual.SetActive(false);
        ConfigureEndPanel(430f, -299f);
        if (shiftTitle != null) SetTitle("Infografía de la jornada");
        BuildInfographicVisual();
        SetActionButton("Ver el debrief", ShowDebrief);
    }

    private void SetTitle(string value)
    {
        shiftTitle.text = value;
        shiftTitle.resizeTextForBestFit = true;
        shiftTitle.resizeTextMinSize = 22;
        shiftTitle.resizeTextMaxSize = 28;
    }

    private void ConfigureEndPanel(float height, float topPosition)
    {
        RectTransform panelRect = shiftEnd.GetComponent<RectTransform>();
        panelRect.sizeDelta = new Vector2(panelRect.sizeDelta.x, height);
        panelRect.anchoredPosition = new Vector2(panelRect.anchoredPosition.x, topPosition);
    }

    private int GetOutcomeState(float average, bool allNeglected)
    {
        if (allNeglected) return 5;
        if (average >= 80f) return 0;
        if (average >= 65f) return 1;
        if (average >= 45f) return 2;
        if (average >= 30f) return 3;
        return 4;
    }

    private float GetAverageValue()
    {
        int total = 0;
        for (int index = 0; index < ValueNames.Length; index++) total += tracker.Get((Values)index);
        return (float)total / ValueNames.Length;
    }

    private int GetJourneyFinalValue(Values value)
    {
        int index = (int)value;
        return Mathf.Clamp(pathInitialValues[index] + journeyValueChanges[index], 0, 100);
    }

    private float GetJourneyFinalAverage()
    {
        int total = 0;
        for (int index = 0; index < ValueNames.Length; index++) total += GetJourneyFinalValue((Values)index);
        return (float)total / ValueNames.Length;
    }

    private bool AreJourneyFinalValuesNeglected()
    {
        for (int index = 0; index < ValueNames.Length; index++)
            if (GetJourneyFinalValue((Values)index) > 5) return false;
        return true;
    }

    private int GetJourneyFinalOutcomeState()
    {
        return GetOutcomeState(GetJourneyFinalAverage(), AreJourneyFinalValuesNeglected());
    }

    private bool AreAllValuesNeglected()
    {
        for (int index = 0; index < ValueNames.Length; index++)
            if (tracker.Get((Values)index) > 5) return false;
        return true;
    }

    private static Color GetOutcomeTint(int state)
    {
        switch (state)
        {
            case 0: return Color.white;
            case 1: return new Color32(224, 224, 224, 255);
            case 2: return new Color32(192, 192, 192, 255);
            case 3: return new Color32(128, 128, 128, 255);
            case 4: return new Color32(64, 64, 64, 255);
            default: return new Color32(28, 28, 28, 255);
        }
    }

    private static string GetOutcomeStateName(int state)
    {
        switch (state)
        {
            case 0: return "Muy bien";
            case 1: return "Bien";
            case 2: return "Normal";
            case 3: return "Mal";
            case 4: return "Muy mal";
            default: return "Inexistente · modo anarquía";
        }
    }

    private string BuildInstitutionSummary()
    {
        return BuildInstitutionSummary(false);
    }

    private string BuildInstitutionSummary(bool journeyFinal)
    {
        int participation = journeyFinal ? GetJourneyFinalValue(Values.PARTICIPATION) : tracker.Get(Values.PARTICIPATION);
        int empathy = journeyFinal ? GetJourneyFinalValue(Values.EMPATHY) : tracker.Get(Values.EMPATHY);
        int care = journeyFinal ? GetJourneyFinalValue(Values.CARE) : tracker.Get(Values.CARE);
        int proactivity = journeyFinal ? GetJourneyFinalValue(Values.PROACTIVITY) : tracker.Get(Values.PROACTIVITY);
        int communication = journeyFinal ? GetJourneyFinalValue(Values.COMMUNICATION) : tracker.Get(Values.COMMUNICATION);
        int recognition = journeyFinal ? GetJourneyFinalValue(Values.RECOGNITION) : tracker.Get(Values.RECOGNITION);
        float citizens = (participation + empathy + care) / 3f;
        float team = (proactivity + communication + recognition) / 3f;
        if (citizens >= 70f && team <= 40f)
            return "Hoy el Ajuntament ha cuidado mucho a la ciudadanía, pero se ha olvidado de su propio equipo.";
        if (team >= 70f && citizens <= 40f)
            return "Hoy el Ajuntament ha sostenido a su equipo, pero ha escuchado poco a la ciudadanía.";
        if (citizens >= 65f && team >= 65f)
            return "Hoy el Ajuntament ha cuidado tanto a la ciudadanía como a su propio equipo.";
        if (citizens <= 35f && team <= 35f)
            return "Hoy el Ajuntament ha dejado desatendidas a la ciudadanía y a su propio equipo.";
        if (citizens - team >= 15f)
            return "Hoy el Ajuntament ha priorizado el bienestar de la ciudadanía por encima del cuidado del equipo.";
        if (team - citizens >= 15f)
            return "Hoy el Ajuntament ha protegido más a su equipo que la atención a la ciudadanía.";
        return "Hoy el Ajuntament ha mantenido un equilibrio entre las necesidades de la ciudadanía y las de su equipo.";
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
        CreateAxisBarRow(parent, y, leftName, leftCount, rightName, rightCount, 11);
    }

    private void CreateAxisBarRow(Transform parent, float y, string leftName, int leftCount, string rightName, int rightCount, int fontSize)
    {
        CreateInfoText(parent, $"{leftName} · {leftCount}", 0f, y, 190f, 18f, fontSize, TextAnchor.MiddleLeft);
        CreateInfoText(parent, $"{rightName} · {rightCount}", 206f, y, 190f, 18f, fontSize, TextAnchor.MiddleRight);
        float leftWidth = leftCount + rightCount > 0 ? 396f * leftCount / (leftCount + rightCount) : 0f;
        CreateInfoImage(parent, 0f, y + 20f, 396f, 10f, new Color32(143, 145, 149, 255));
        if (leftWidth > 0f)
            CreateInfoImage(parent, 0f, y + 20f, leftWidth, 10f, new Color32(67, 139, 250, 255));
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
            ConfigureEndPanel(520f, -230f);
            if (shiftTitle != null) shiftTitle.text = "Debrief con Cubètic";
            if (infographicVisual != null) infographicVisual.SetActive(false);
            if (outcomeVisual != null) outcomeVisual.SetActive(false);
            shiftResult.gameObject.SetActive(true);
            shiftResult.supportRichText = true;
            shiftResult.text = BuildDebriefContent();
            shiftResult.resizeTextForBestFit = true;
            shiftResult.resizeTextMinSize = 14;
            shiftResult.resizeTextMaxSize = 18;
            shiftResult.rectTransform.anchoredPosition = new Vector2(30f, -70f);
            shiftResult.rectTransform.sizeDelta = new Vector2(396f, 185f);
            reflection.text = "¿Qué ha priorizado el Ajuntament?\n¿A quién ha afectado esta decisión?\n¿Qué pasaría si el Ajuntament hiciera esto siempre?";
            reflection.alignment = TextAnchor.UpperLeft;
            reflection.fontSize = 17;
            reflection.resizeTextForBestFit = true;
            reflection.resizeTextMinSize = 14;
            reflection.resizeTextMaxSize = 17;
            reflection.rectTransform.anchoredPosition = new Vector2(30f, -270f);
            reflection.rectTransform.sizeDelta = new Vector2(396f, 105f);
            reflection.gameObject.SetActive(true);
            SetActionButton("Volver a Sant Boi", FinishDailyDebrief, -450f);
            return;
        }
        FinishDailyDebrief();
    }

    private string BuildDebriefContent()
    {
        if (hardestCard == null) return "<b>La jornada no ha registrado ninguna decisión.\n\nTercera vía:</b> continuar el camino con una nueva jornada.";

        CardDecision decision = hardestCard.GetDecision(hardestChoice);
        List<string> reinforced = new List<string>();
        List<string> neglected = new List<string>();
        foreach (ValueEffect effect in decision.Effects)
        {
            string valueName = SpanishValueName(effect.Value);
            if (effect.Amount > 0 && !reinforced.Contains(valueName)) reinforced.Add(valueName);
            if (effect.Amount < 0 && !neglected.Contains(valueName)) neglected.Add(valueName);
        }

        string valueConflict = "La decisión ponía en tensión " +
            (reinforced.Count > 0 ? string.Join(", ", reinforced) : "los valores del servicio") +
            (neglected.Count > 0 ? " con " + string.Join(", ", neglected) + "." : ".");
        string debrief = hardestCard.Debrief ?? string.Empty;
        const string thirdWayMarker = "Tercera vía:";
        int thirdWayIndex = debrief.IndexOf(thirdWayMarker, System.StringComparison.OrdinalIgnoreCase);
        string thirdWay = thirdWayIndex >= 0
            ? debrief.Substring(thirdWayIndex + thirdWayMarker.Length).Trim()
            : debrief.Trim();
        if (string.IsNullOrWhiteSpace(thirdWay))
            thirdWay = "No hay una tercera vía escrita para esta carta todavía.";

        string characterName = hardestCard.Character != null ? hardestCard.Character.DisplayName : hardestCard.Id;
        return $"<b>La carta más difícil · {characterName}</b>\n{hardestCard.Text}\n\n" +
            $"<b>Qué valores chocaban</b>\n{valueConflict}\n\n" +
            $"<b>Tercera vía de Cubètic</b>\n{thirdWay}";
    }

    private static string SpanishValueName(Values value)
    {
        switch (value)
        {
            case Values.PROACTIVITY: return "proactividad";
            case Values.COMMUNICATION: return "comunicación";
            case Values.PARTICIPATION: return "participación";
            case Values.RECOGNITION: return "reconocimiento";
            case Values.EMPATHY: return "empatía";
            default: return "cuidado";
        }
    }

    private void StartNextShift()
    {
        for (int index = 0; index < shiftValueChanges.Length; index++)
            previousShiftValueChanges[index] = shiftValueChanges[index];
        previousShiftAvailable = true;
        showingDebrief = false;
        StartShift();
    }

    private void FinishDailyDebrief()
    {
        tracker.ResetAll();
        RefreshValues();
        if (completedShifts >= journeysPerPath)
        {
            ShowFinalGameScreen();
            return;
        }

        ShowSantBoiView(false);
    }

    private void ShowSantBoiView(bool isHome)
    {
        ConfigureEndPanel(520f, -230f);
        SetTitle(isHome ? "Sant Boi" : "Sant Boi · Jornada completada");
        if (infographicVisual != null) infographicVisual.SetActive(false);
        if (journeyFinalVisual != null) journeyFinalVisual.SetActive(false);
        if (outcomeVisual != null)
        {
            outcomeVisual.SetActive(true);
            if (isHome)
            {
                int finalState = GetJourneyFinalOutcomeState();
                Image townHallImage = outcomeVisual.GetComponentInChildren<Image>(true);
                if (townHallImage != null) townHallImage.color = GetOutcomeTint(finalState);
                if (outcomeStateLabel != null) outcomeStateLabel.text = "Estado final · " + GetOutcomeStateName(finalState);
                if (outcomeSummaryLabel != null) outcomeSummaryLabel.text = BuildInstitutionSummary(true);
            }
        }
        shiftResult.gameObject.SetActive(false);
        reflection.gameObject.SetActive(false);
        if (isHome)
        {
            SetActionButton("Nueva partida", () =>
            {
                shiftEnd.SetActive(false);
                StartNewJourney();
            }, -450f);
            
            if(finalPanel != null) Destroy(finalPanel);
        }
        else
            SetActionButton($"Empezar jornada {completedShifts + 1} de {journeysPerPath}", StartNextShift, -450f);
        shiftEnd.SetActive(true);
    }

    private void StartNewJourney()
    {
        journeyStarted = false;
        showingDebrief = false;
        previousShiftAvailable = false;
        voluntaryCommitment = string.Empty;
        if (shiftEnd != null) shiftEnd.SetActive(false);
        StartShift();
    }

    private void ShowFinalGameScreen()
    {
        ConfigureEndPanel(840f, -60f);
        SetTitle("Final del camí");
        if (outcomeVisual != null) outcomeVisual.SetActive(false);
        if (infographicVisual != null) infographicVisual.SetActive(false);
        shiftResult.gameObject.SetActive(false);
        reflection.gameObject.SetActive(false);
        BuildJourneyFinalVisual();
        SetActionButton("Volver a Sant Boi", () => ShowSantBoiView(true), -760f);
        shiftEnd.SetActive(true);
    }

    private void BuildJourneyFinalVisual()
    {
        if (journeyFinalVisual != null) Destroy(journeyFinalVisual);
        journeyFinalVisual = new GameObject("Resumen final del camí", typeof(RectTransform));
        RectTransform viewport = CreateScrollViewport(shiftEnd.transform, 30f, 54f, 396f, 680f);
        RectTransform root = journeyFinalVisual.GetComponent<RectTransform>();
        root.SetParent(viewport, false);
        SetTopLeftRect(root, 0f, 0f, 396f, 700f);
        ScrollRect finalScroll = viewport.GetComponent<ScrollRect>();
        finalScroll.content = root;

        CreateInfoText(root.transform, "El Ajuntament al final del camí", 0f, 0f, 396f, 27f, 18, TextAnchor.MiddleLeft, FontStyle.Bold);
        CreateJourneyStateImage(root.transform, 0f, 34f, pathInitialState, "Inicio · autodiagnóstico", 13);
        CreateJourneyStateImage(root.transform, 204f, 34f, GetJourneyFinalOutcomeState(), $"Final · jornada {completedShifts}", 13);

        CreateInfoText(root.transform, "Infografía del recorrido", 0f, 208f, 396f, 26f, 18, TextAnchor.MiddleLeft, FontStyle.Bold);
        string shiftText = journeyShiftSummaries.Count == 0 ? "Sin jornadas registradas." : string.Join("\n", journeyShiftSummaries);
        CreateInfoText(root.transform, shiftText, 0f, 238f, 396f, 108f, 14, TextAnchor.UpperLeft);
        List<string> stories = new List<string>(journeyStoryNames);
        stories.Sort(System.StringComparer.OrdinalIgnoreCase);
        CreateInfoText(root.transform, "Historias: " + (stories.Count == 0 ? "ninguna" : string.Join(" · ", stories)), 0f, 349f, 396f, 36f, 14, TextAnchor.UpperLeft);

        int strongest = 0;
        int weakest = 0;
        for (int i = 1; i < journeyValueChanges.Length; i++)
        {
            if (journeyValueChanges[i] > journeyValueChanges[strongest]) strongest = i;
            if (journeyValueChanges[i] < journeyValueChanges[weakest]) weakest = i;
        }
        CreateInfoText(root.transform, $"Más reforzado: {ValueNames[strongest]} ({journeyValueChanges[strongest]:+0;-#})\nMás descuidado: {ValueNames[weakest]} ({journeyValueChanges[weakest]:+0;-#})", 0f, 389f, 396f, 43f, 14, TextAnchor.MiddleLeft);
        CreateAxisBarRow(root.transform, 439f, "Persona", CountJourneyPriority("Persona"), "Procedimiento", CountJourneyPriority("Procedimiento"), 14);
        CreateAxisBarRow(root.transform, 479f, "Equipo", CountJourneyPriority("Equipo"), "Ciudadanía", CountJourneyPriority("Ciudadanía"), 14);

        int level = Mathf.Clamp(Mathf.CeilToInt(GetJourneyFinalAverage() / 20f), 1, 5);
        CreateInfoText(root.transform, $"Nivel Influètic/a · {level}/5", 0f, 527f, 396f, 30f, 18, TextAnchor.MiddleLeft, FontStyle.Bold);
        CreateInfoText(root.transform, "¿Qué compromiso quieres llevarte? (voluntario y privado)", 0f, 565f, 396f, 44f, 14, TextAnchor.MiddleLeft);
        CreateCommitmentInput(root.transform, 0f, 615f, 396f, 84f);
        Canvas.ForceUpdateCanvases();
        if (finalScroll.viewport != null && finalScroll.content != null)
            finalScroll.verticalNormalizedPosition = 1f;
    }

    private RectTransform CreateScrollViewport(Transform parent, float x, float y, float width, float height)
    {
        GameObject viewportObject = new GameObject("Desplazamiento del resumen", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
        finalPanel = viewportObject;
        viewportObject.transform.SetParent(parent, false);
        RectTransform viewport = viewportObject.GetComponent<RectTransform>();
        SetTopLeftRect(viewport, x, y, width, height);
        Image hitArea = viewportObject.GetComponent<Image>();
        hitArea.color = new Color(1f, 1f, 1f, 0f);
        hitArea.raycastTarget = true;
        ScrollRect scroll = viewportObject.GetComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 36f;
        return viewport;
    }

    private void CreateJourneyStateImage(Transform parent, float x, float y, int state, string caption, int captionFontSize)
    {
        GameObject imageObject = new GameObject("Estado del Ajuntament", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        imageObject.transform.SetParent(parent, false);
        SetTopLeftRect(imageObject.GetComponent<RectTransform>(), x, y, 190f, 112f);
        Image image = imageObject.GetComponent<Image>();
        image.sprite = townHallSprite;
        image.preserveAspect = true;
        image.color = GetOutcomeTint(state);
        image.raycastTarget = false;
        CreateInfoText(parent, caption + "\n" + GetOutcomeStateName(state), x, y + 114f, 190f, 44f, captionFontSize, TextAnchor.UpperCenter);
    }

    private void CreateCommitmentInput(Transform parent, float x, float y, float width, float height)
    {
        GameObject fieldObject = new GameObject("Compromiso voluntario", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(InputField));
        fieldObject.transform.SetParent(parent, false);
        SetTopLeftRect(fieldObject.GetComponent<RectTransform>(), x, y, width, height);
        Image background = fieldObject.GetComponent<Image>();
        background.color = new Color32(255, 255, 255, 220);
        commitmentInput = fieldObject.GetComponent<InputField>();
        commitmentInput.contentType = InputField.ContentType.Standard;
        commitmentInput.lineType = InputField.LineType.MultiLineNewline;

        Text text = CreateInfoText(fieldObject.transform, string.Empty, 8f, 4f, width - 16f, height - 8f, 16, TextAnchor.UpperLeft);
        text.color = new Color32(37, 49, 54, 255);
        text.raycastTarget = true;
        commitmentInput.textComponent = text;
        Text placeholder = CreateInfoText(fieldObject.transform, "Escribe aquí tu compromiso…", 8f, 4f, width - 16f, height - 8f, 16, TextAnchor.UpperLeft);
        placeholder.color = new Color32(120, 120, 120, 255);
        commitmentInput.placeholder = placeholder;
        commitmentInput.onValueChanged.AddListener(value => voluntaryCommitment = value);
        commitmentInput.text = voluntaryCommitment;
    }

    private int CountJourneyPriority(string label)
    {
        return journeyPriorityCounts.TryGetValue(label, out int count) ? count : 0;
    }

    private void SetActionButton(string label, UnityEngine.Events.UnityAction action, float y = -360f)
    {
        Button actionButton = shiftEnd.GetComponentInChildren<Button>(true);
        if (actionButton == null) return;
        actionButton.onClick.RemoveAllListeners();
        actionButton.onClick.AddListener(action);
        Text buttonLabel = actionButton.GetComponentInChildren<Text>(true);
        if (buttonLabel != null) buttonLabel.text = label;
        RectTransform buttonRect = actionButton.GetComponent<RectTransform>();
        buttonRect.anchoredPosition = new Vector2(30f, y);
    }
}
