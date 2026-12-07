using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using DataEnumDefines;
using GamePlay;

public class PlatingComponent : CookingComponent
{
    private enum Phase
    {
        None,
        OrderSelect, // ② 주문서 선택
        Select,      // ③ 격자에서 재료 선택
        Ending,
        Serving,
    }

    private class GridSlot
    {
        public string itemID;
        public int grade;
    }

    private static readonly Color CellColor = Color.white;
    private static readonly Color CursorColor = new Color(1f, 0.85f, 0.2f, 0.9f);
    private static readonly Color MistakeColor = new Color(1f, 0.35f, 0.35f, 1f);
    private static readonly Color RowColor = Color.white;
    private static readonly Color RowReadyColor = new Color(0.7f, 1f, 0.7f, 1f);
    private static readonly Color RowTextColor = new Color(0.25f, 0.15f, 0.08f, 1f);
    private static readonly Color RowAimedTextColor = new Color(0.8f, 0.2f, 0.1f, 1f);

    private const float GuideAlpha = 0.25f;
    private const float HoldMinScale = 0.85f;
    private const float ReadyRefreshInterval = 0.2f;

    [Header("Settings")]
    [SerializeField] private float holdTime = 0.5f;           // 재료를 고르기 위해 스페이스를 누르고 있어야 하는 시간
    [SerializeField] private float resultDisplayDuration = 1.5f;
    [SerializeField] private float cellSize = 60f;
    [SerializeField] private string waterItemID = "WATER";   // 미끼가 모자랄 때 칸을 채우는 물 아이템
    [SerializeField] private Sprite waterSprite;             // 물 아이템은 Item 데이터에 없으므로 아이콘을 직접 지정
    [SerializeField] private Vector4 orderListPadding = new Vector4(14f, 34f, 14f, 12f); // 좌, 상, 우, 하

    [Header("Wrong Feedback")]
    [SerializeField] private float wrongFlashDuration = 0.35f;
    [SerializeField] private float shakeDuration = 0.3f;
    [SerializeField] private float shakeStrength = 10f;
    [SerializeField] private int shakeVibrato = 20;

    [Header("Prefabs (비워두면 코드로 기본 모양을 생성)")]
    [SerializeField] private PlatingCellView cellPrefab;
    [SerializeField] private PlatingCellView orderRowPrefab;

    [Header("UI")]
    [SerializeField] private RectTransform orderListRoot;
    [SerializeField] private RectTransform plateGridRoot;    // 격자 판. Image 가 있으면 오답 때 붉게 깜빡인다
    [SerializeField] private Image timeGaugeImage;           // Image Type = Filled

    [Header("Test (식당 운영/[plating] 데이터 연동 전 임시)")]
    [SerializeField] private List<PlatingRecipe> testOrders = new List<PlatingRecipe>();
    [SerializeField] private bool useDataOrdersIfEmpty = true;
    [SerializeField] private int dataOrderCount = 3;
    [SerializeField] private float defaultTimeLimit = 30f;
    [SerializeField] private float defaultMistakePenalty = 3f;
    [SerializeField] private bool grantTestIngredientsOnOpen = false;

    private DataManager dataManager;
    private InventoryManager inventory;
    private GamePlay.OrderBoard orderBoard;

    private Phase phase = Phase.None;
    private readonly List<PlatingOrder> orders = new List<PlatingOrder>();
    private readonly List<PlatingOrder> _menuOrders = new List<PlatingOrder>();
    private readonly List<PlatingCellView> orderRows = new List<PlatingCellView>();
    private int aimIndex;
    private float readyRefreshTimer;

    private PlatingRecipe nowRecipe; // 시작한 레시피. 미니게임이 끝날 때까지 고정

    private GridSlot[] slots;
    private readonly List<PlatingCellView> cells = new List<PlatingCellView>();
    private int cursor;
    private readonly Dictionary<string, int> _placedCounts = new Dictionary<string, int>();
    private readonly List<PlatingCellView> _dishCells = new List<PlatingCellView>();
    private RectTransform _pickerRoot;
    private CanvasGroup _pickerFade;
    private Tween _shuffleTween;
    private RectTransform _dishRoot;
    private TMP_Text _goalLabel;
    private TMP_Text _selectionLabel;
    private GridSlot[] _dishSlots;
    private string[] _guides;
    private GridSlot _held;
    private PlatingOrder _activeOrder;
    private int _dishCursor;
    private int _placedCount;
    private int _earnedStars;
    private int _lostStars;
    private float _overtime;
    private int _finishedStars;
    private bool _hasPendingDish;
    private TMP_Text _serveArrow;
    private Camera _worldCamera;
    private RectTransform _canvasRect;
    private int _openingFrame;
    private GameClock _clock;
    private RectTransform _holdGauge;
    private Canvas _serveCanvas;

    private bool holding;
    private float holdTimer;

    private float timeRemaining;
    private Vector2Int lastMoveDir;

    private Image boardImage;
    private Tween shakeTween;
    private Sequence flashSequence;

    private Coroutine endingRoutine;

    private readonly Dictionary<string, Sprite> iconCache = new Dictionary<string, Sprite>();

    // ───────────────────────── 외부 연동 ─────────────────────────

    // 식당 운영이 발행한 주문서를 넘겨준다. 미니게임을 열기 전에 호출해야 한다.
    public void SetOrders(IEnumerable<PlatingOrder> newOrders)
    {
        orders.Clear();
        if (newOrders != null)
            orders.AddRange(newOrders);
    }

    // 손님의 인내심이 바닥나 떠났을 때 식당 운영이 호출한다.
    public void NotifyCustomerLeft(PlatingOrder order)
    {
        int index = orders.IndexOf(order);
        if (index < 0)
            return;

        orders.RemoveAt(index);

        if (ReferenceEquals(order, _activeOrder) && (phase == Phase.Select || _hasPendingDish))
        {
            string message = GetText("STR_UI_Plating_CustomerLeft");
            if (_hasPendingDish)
            {
                _hasPendingDish = false;
                inventory.RemoveItem(nowRecipe.outputItemID, _finishedStars);
                cookingManager?.HideCompletedItem();
                if (endingRoutine != null)
                {
                    StopCoroutine(endingRoutine);
                    endingRoutine = null;
                }
            }
            else if (_placedCount > 0)
            {
                message += "\n" + GetText("STR_UI_Plating_Discarded");
            }

            SystemMessageUI.Show(message);
            ResetPlayState();
            EnterOrderSelect();
            return;
        }

        RefreshOpenOrderList();
    }

    private void HandleOrderAdded(PlatingOrder order)
    {
        if (orders.Contains(order))
        {
            return;
        }

        orders.Add(order);
        RefreshOpenOrderList();
    }

    private void RefreshOpenOrderList()
    {
        if (phase == Phase.OrderSelect || phase == Phase.Select || phase == Phase.Serving || _hasPendingDish)
        {
            RebuildOrderRows();
        }
    }

    private void UnsubscribeOrderBoard()
    {
        if (orderBoard == null)
            return;

        orderBoard.OnOrderAdded -= HandleOrderAdded;
        orderBoard.OnOrderRemoved -= NotifyCustomerLeft;
        orderBoard = null;
    }

    // ───────────────────────── 생명주기 ─────────────────────────

    public override void InitCooking()
    {
        base.InitCooking();

        if (cookingManager == null)
            cookingManager = FindFirstObjectByType<CookingManager>();
        dataManager = FindFirstObjectByType<DataManager>();
        inventory = FindFirstObjectByType<InventoryManager>();
        if (plateGridRoot != null)
            boardImage = plateGridRoot.GetComponent<Image>();

        // 식당 운영(OrderBoard)이 있으면 손님 주문을 쓰고, 없을 때만 임시 테스트 주문을 쓴다
        UnsubscribeOrderBoard();
        orderBoard = FindFirstObjectByType<GamePlay.OrderBoard>();
        if (orderBoard != null)
        {
            SetOrders(orderBoard.PlatingOrders);
            orderBoard.OnOrderAdded += HandleOrderAdded;
            orderBoard.OnOrderRemoved += NotifyCustomerLeft;
        }
        else if (orders.Count == 0)
        {
            LoadTestOrders();
        }

        if (grantTestIngredientsOnOpen)
            GrantTestIngredients();

        _openingFrame = Time.frameCount;
        isPlaying = true;
        lastMoveDir = Vector2Int.zero;
        ResetPlayState();
        if (orders.Count == 0)
        {
            SystemMessageUI.Show(GetText("STR_UI_Plating_NoOrder"));
            cookingManager?.CloseCooking();
            return;
        }

        _clock = FindFirstObjectByType<GameClock>();
        if (_clock != null)
        {
            _clock.ContinuesDuringPlating = true;
        }
        EnterOrderSelect();
    }

    public override void OnCookingEnd()
    {
        UnsubscribeOrderBoard();
        if (_hasPendingDish)
        {
            inventory.RemoveItem(nowRecipe.outputItemID, _finishedStars);
            _hasPendingDish = false;
        }
        ResetPlayState();
        StopAllCoroutines();
        endingRoutine = null;
        isPlaying = false;
        phase = Phase.None;

        base.OnCookingEnd();
    }

    private void OnDisable()
    {
        if (_clock != null)
        {
            _clock.ContinuesDuringPlating = false;
        }
        KillFeedbackTweens();
    }

    protected override ENUMGRADE JudgeResult()
    {
        return ENUMGRADE.NORMAL;
    }

    protected override void EndMiniGame()
    {
        Succeed();
    }

    // ───────────────────────── 입력 ─────────────────────────

    protected override void Update()
    {
        if (!isPlaying)
            return;

        if (WasCancelPressed())
        {
            HandleCancel();
            if (!isPlaying)
                return;
        }

        base.Update(); // OnMove 호출

        switch (phase)
        {
            case Phase.OrderSelect:
                readyRefreshTimer -= Time.deltaTime;
                if (readyRefreshTimer <= 0f)
                {
                    readyRefreshTimer = ReadyRefreshInterval;
                    RefreshOrderRows();
                }
                RefreshPatience();
                break;

            case Phase.Select:
                TickTime();
                UpdateHold();
                RefreshPatience();
                break;

            case Phase.Serving:
                RefreshPatience();
                UpdateServeArrow();
                break;
        }
    }

    protected override void OnMove(Vector2 moveInput)
    {
        // 방향키 한 번 누를 때마다 한 칸 이동 (눌린 채로 유지해도 반복하지 않음)
        Vector2Int dir = Vector2Int.zero;
        if (Mathf.Abs(moveInput.x) >= Mathf.Abs(moveInput.y))
        {
            if (moveInput.x > 0.5f) dir = Vector2Int.right;
            else if (moveInput.x < -0.5f) dir = Vector2Int.left;
        }
        else
        {
            if (moveInput.y > 0.5f) dir = Vector2Int.up;
            else if (moveInput.y < -0.5f) dir = Vector2Int.down;
        }

        bool pressedNow = dir != Vector2Int.zero && lastMoveDir == Vector2Int.zero;
        lastMoveDir = dir;
        if (!pressedNow)
            return;

        switch (phase)
        {
            case Phase.OrderSelect:
                MoveAim(dir);
                break;

            case Phase.Serving:
                if (dir.x != 0)
                {
                    MoveAim(dir);
                }
                break;

            case Phase.Select:
                if (holding)
                    break;
                if (_held == null)
                {
                    cursor = MoveCursor(cursor, nowRecipe.difficulty, dir);
                }
                else
                {
                    _dishCursor = MoveCursor(_dishCursor, nowRecipe.dishSize, dir);
                }
                RefreshGridUI();
                break;
        }
    }

    protected override void Interact()
    {
        if (Time.frameCount == _openingFrame)
        {
            return;
        }

        switch (phase)
        {
            case Phase.OrderSelect:
                TryFire();
                break;

            case Phase.Serving:
                ServeDish();
                break;

            case Phase.Select:
                if (_held != null)
                {
                    PlaceHeld();
                    break;
                }
                if (holding)
                {
                    break;
                }
                holding = true;
                holdTimer = 0f;
                break;
        }
    }

    private static bool WasCancelPressed()
    {
        return (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            || (Gamepad.current != null && Gamepad.current.buttonEast.wasPressedThisFrame);
    }

    private void HandleCancel()
    {
        switch (phase)
        {
            case Phase.OrderSelect:
                cookingManager?.CloseCooking();
                break;

            case Phase.Select:
                DiscardPlate();
                ResetPlayState();
                EnterOrderSelect();
                break;
        }
    }

    // ───────────────────────── ② 주문서 선택 ─────────────────────────

    private void EnterOrderSelect()
    {
        phase = Phase.OrderSelect;
        isPlaying = true;
        _menuOrders.Clear();
        aimIndex = 0;
        readyRefreshTimer = ReadyRefreshInterval;

        SetVisible(plateGridRoot, false);
        if (timeGaugeImage != null)
            timeGaugeImage.gameObject.SetActive(false);

        RebuildOrderRows();
        SetVisible(orderListRoot, true);
        inventory?.SetCookingInventoryVisible(true);
    }

    private void MoveAim(Vector2Int dir)
    {
        if (_menuOrders.Count <= 1)
            return;

        int step = (dir == Vector2Int.right || dir == Vector2Int.down) ? 1 : -1;
        aimIndex = (aimIndex + step + _menuOrders.Count) % _menuOrders.Count;
        RefreshOrderRows();
    }

    private void TryFire()
    {
        if (_menuOrders.Count == 0)
        {
            SystemMessageUI.Show(GetText("STR_UI_Plating_NoOrder"));
            return;
        }

        PlatingOrder order = _menuOrders[aimIndex];
        if (IsOrderReadyToServe(aimIndex))
            return;

        if (inventory == null || !order.recipe.Validate(out _))
        {
            Debug.LogError($"PlatingComponent: '{order.recipe.name}' 설정 또는 인벤토리 연결 오류");
            SystemMessageUI.Show(GetText("STR_UI_Plating_RecipeError"));
            return;
        }

        Dictionary<string, int> shortages = GetShortages(order.recipe);
        if (shortages.Count > 0)
        {
            string format = GetText("STR_UI_Plating_Shortage");
            SystemMessageUI.Show(string.Join("\n", shortages.Select(entry =>
                string.Format(format, GetItemName(entry.Key), entry.Value))));
            return;
        }

        StartPlating(order);
    }

    // 보유 수량이 필요 수량보다 적은 재료 → 부족한 개수
    private Dictionary<string, int> GetShortages(PlatingRecipe recipe)
    {
        Dictionary<string, int> shortages = new Dictionary<string, int>();
        foreach (string itemID in recipe.DistinctItemIDs)
        {
            int owned = inventory != null ? inventory.GetCount(itemID) : 0;
            int required = recipe.GetRequiredCount(itemID);
            if (owned < required)
                shortages[itemID] = required - owned;
        }
        return shortages;
    }

    private void RebuildOrderRows()
    {
        PlatingOrder previous = aimIndex < _menuOrders.Count ? _menuOrders[aimIndex] : null;
        _menuOrders.Clear();
        _menuOrders.AddRange(orders);
        aimIndex = Mathf.Max(0, _menuOrders.IndexOf(previous));

        foreach (PlatingCellView row in orderRows)
        {
            row.gameObject.SetActive(false);
            Destroy(row.gameObject);
        }
        orderRows.Clear();
        _patienceGauges.Clear();

        if (orderListRoot == null)
            return;

        for (int i = 0; i < _menuOrders.Count; i++)
        {
            PlatingCellView row = CreateCell(orderListRoot, orderRowPrefab);
            row.gameObject.name = $"OrderRow_{i + 1:00}";
            if (orderRowPrefab == null)
            {
                row.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, 32f);
                row.Icon.gameObject.SetActive(false);
                row.Label.alignment = TextAlignmentOptions.MidlineLeft;
                row.Label.fontSize = 18f;
                RectTransform labelRect = row.Label.rectTransform;
                labelRect.anchorMin = Vector2.zero;
                labelRect.anchorMax = Vector2.one;
                labelRect.offsetMin = new Vector2(8f, 0f);
                labelRect.offsetMax = new Vector2(-8f, 0f);
            }
            orderRows.Add(row);
            GameObject gaugeObject = new GameObject("PatienceGauge", typeof(RectTransform), typeof(Image));
            RectTransform gaugeRect = gaugeObject.GetComponent<RectTransform>();
            gaugeRect.SetParent(row.transform, false);
            gaugeRect.anchorMin = Vector2.zero;
            gaugeRect.anchorMax = Vector2.right;
            gaugeRect.offsetMin = new Vector2(4f, 1f);
            gaugeRect.offsetMax = new Vector2(-4f, 4f);
            Image gauge = gaugeObject.GetComponent<Image>();
            gauge.color = new Color(0.64f, 0.37f, 0.1f);
            gauge.raycastTarget = false;
            _patienceGauges.Add(gauge);
        }

        EnsureVerticalLayout(orderListRoot);
        RefreshOrderRows();
    }

    private void RefreshOrderRows()
    {
        string quantityFormat = GetText("STR_UI_Plating_DishQuantity");
        for (int i = 0; i < orderRows.Count && i < _menuOrders.Count; i++)
        {
            PlatingRecipe recipe = _menuOrders[i].recipe;
            bool aimed = i == aimIndex;
            bool servable = IsOrderReadyToServe(i);
            bool ready = !servable && GetShortages(recipe).Count == 0;

            string text = string.Format(quantityFormat, recipe.DisplayText,
                GetFinishedDishCount(recipe), CountOrdersFor(recipe));
            if (servable)
            {
                text += "  " + GetText("STR_UI_Plating_Servable");
            }
            if (aimed)
            {
                text = "▶ " + text;
            }

            orderRows[i].Label.text = text;
            orderRows[i].Background.color = ready ? RowReadyColor : RowColor;
            orderRows[i].Label.color = aimed ? RowAimedTextColor : RowTextColor;
        }
    }

    private static bool IsSameDish(PlatingRecipe first, PlatingRecipe second)
    {
        return ReferenceEquals(first, second) ||
            (first != null && second != null && !string.IsNullOrEmpty(first.outputItemID) &&
                first.outputItemID == second.outputItemID);
    }

    private int CountOrdersFor(PlatingRecipe recipe)
    {
        int count = 0;
        foreach (PlatingOrder order in orders)
        {
            if (IsSameDish(order.recipe, recipe))
            {
                count++;
            }
        }

        return count;
    }

    private bool IsOrderReadyToServe(int index)
    {
        PlatingOrder order = _menuOrders[index];
        int available = GetFinishedDishCount(order.recipe);
        if (_hasPendingDish && IsSameDish(_activeOrder.recipe, order.recipe))
        {
            if (ReferenceEquals(order, _activeOrder))
            {
                return true;
            }
            available--;
        }

        for (int i = 0; i < index && available > 0; i++)
        {
            if (IsSameDish(_menuOrders[i].recipe, order.recipe) &&
                (!_hasPendingDish || !ReferenceEquals(_menuOrders[i], _activeOrder)))
            {
                available--;
            }
        }

        return available > 0;
    }

    private void RefreshPatience()
    {
        if (orderBoard == null)
        {
            return;
        }

        for (int i = 0; i < orderRows.Count; i++)
        {
            CustomerController customer = orderBoard.GetCustomer(_menuOrders[i]);
            Image gauge = _patienceGauges[i];
            float ratio = customer != null ? Mathf.Clamp01(customer.PatienceRatio) : 0f;
            gauge.rectTransform.anchorMax = new Vector2(ratio, 0f);
        }
    }

    private readonly List<Image> _patienceGauges = new List<Image>();

    private int GetFinishedDishCount(PlatingRecipe recipe)
    {
        return !string.IsNullOrEmpty(recipe.outputItemID) && inventory != null
            ? inventory.GetCount(recipe.outputItemID)
            : 0;
    }

    // ───────────────────────── ③ 재료 선택 ─────────────────────────

    private void StartPlating(PlatingOrder order)
    {
        ResetPlayState();
        _activeOrder = order;
        nowRecipe = order.recipe;
        _guides = new string[nowRecipe.dishSize * nowRecipe.dishSize];
        _dishSlots = new GridSlot[_guides.Length];
        int guideIndex = 0;
        foreach (PlatingIngredient ingredient in nowRecipe.ingredients)
        {
            for (int i = 0; i < ingredient.count; i++)
            {
                _guides[guideIndex++] = ingredient.itemID;
            }
        }

        Shuffle(_guides);
        slots = BuildSlots();
        SetVisible(plateGridRoot, true);
        PrepareBoard();
        Canvas.ForceUpdateCanvases();
        BuildGrid(_pickerRoot, nowRecipe.difficulty, cells);
        BuildGrid(_dishRoot, nowRecipe.dishSize, _dishCells);
        cursor = 0;
        timeRemaining = nowRecipe.timeLimit;
        phase = Phase.Select;
        inventory?.SetCookingInventoryVisible(false);
        if (timeGaugeImage != null)
        {
            timeGaugeImage.gameObject.SetActive(nowRecipe.timeLimit > 0f);
        }

        RefreshGridUI();
        RefreshTimeUI();
    }

    private GridSlot[] BuildSlots()
    {
        int capacity = nowRecipe.difficulty * nowRecipe.difficulty;
        List<GridSlot> result = new List<GridSlot>(capacity);
        List<GridSlot> extraGrades = new List<GridSlot>();
        HashSet<string> needed = new HashSet<string>(nowRecipe.DistinctItemIDs);
        foreach (string itemId in needed)
        {
            List<int> grades = inventory.GetOwnedGrades(itemId);
            for (int i = 0; i < grades.Count; i++)
            {
                GridSlot slot = new GridSlot { itemID = itemId, grade = grades[i] };
                if (i == 0)
                {
                    result.Add(slot);
                }
                else
                {
                    extraGrades.Add(slot);
                }
            }
        }

        extraGrades.Sort((first, second) => second.grade.CompareTo(first.grade));
        result.AddRange(extraGrades.Take(capacity - result.Count));

        var itemRows = dataManager?.dataStorage?.ItemData;
        if (itemRows != null)
        {
            List<string> bait = itemRows
                .Where(row => !needed.Contains(row.Key) && row.Key != waterItemID &&
                    row.Value.ICONPATH?.StartsWith("Cooking/Ingredients/", System.StringComparison.OrdinalIgnoreCase) == true)
                .Select(row => row.Key).ToList();
            Shuffle(bait);
            foreach (string itemId in bait.Take(capacity - result.Count))
            {
                List<int> grades = inventory.GetOwnedGrades(itemId);
                result.Add(new GridSlot { itemID = itemId, grade = grades.Count > 0 ? grades[Random.Range(0, grades.Count)] : 0 });
            }
        }

        while (result.Count < capacity)
        {
            result.Add(new GridSlot { itemID = waterItemID });
        }

        Shuffle(result);
        return result.ToArray();
    }

    private void UpdateHold()
    {
        if (!holding)
            return;

        if (interactAction == null || !interactAction.IsPressed())
        {
            CancelHold();
            return;
        }

        holdTimer += Time.deltaTime;
        float t = Mathf.Clamp01(holdTimer / Mathf.Max(0.01f, holdTime));
        _holdGauge.SetParent(cells[cursor].transform, false);
        _holdGauge.anchorMax = new Vector2(t, 0f);
        _holdGauge.gameObject.SetActive(true);
        SetCellScale(cursor, Mathf.Lerp(1f, HoldMinScale, t));

        if (holdTimer >= holdTime)
        {
            CancelHold();
            ResolvePick();
        }
    }

    private void CancelHold()
    {
        holding = false;
        holdTimer = 0f;
        SetCellScale(cursor, 1f);
        if (_holdGauge != null)
        {
            _holdGauge.gameObject.SetActive(false);
            _holdGauge.SetParent(_pickerRoot, false);
        }
    }

    private void SetCellScale(int index, float scale)
    {
        if (index >= 0 && index < cells.Count)
            cells[index].transform.localScale = Vector3.one * scale;
    }

    private void ResolvePick()
    {
        GridSlot slot = slots[cursor];
        if (!inventory.RemoveItem(slot.itemID, slot.grade))
        {
            SystemMessageUI.Show(GetText("STR_UI_Plating_NotOwned"));
            return;
        }

        _placedCounts.TryGetValue(slot.itemID, out int placed);
        if (placed >= nowRecipe.GetRequiredCount(slot.itemID))
        {
            if (nowRecipe.timeLimit > 0f)
            {
                timeRemaining = Mathf.Max(0f, timeRemaining - nowRecipe.mistakePenalty);
            }
            int missedSlot = cursor;
            ShufflePicker();
            PlayWrongFeedback(missedSlot);
            RefreshTimeUI();
            return;
        }

        _held = slot;
        _dishCursor = Random.Range(0, _dishSlots.Length);
        RefreshGridUI();
    }

    private void PlaceHeld()
    {
        if (_dishSlots[_dishCursor] != null)
        {
            SystemMessageUI.Show(GetText("STR_UI_Plating_Occupied"));
            return;
        }

        _dishSlots[_dishCursor] = _held;
        _placedCounts.TryGetValue(_held.itemID, out int placed);
        _placedCounts[_held.itemID] = placed + 1;
        _placedCount++;
        _earnedStars += _held.grade;
        if (_guides[_dishCursor] == _held.itemID)
        {
            _earnedStars++;
        }

        _held = null;
        ShufflePicker();
        if (_placedCount == nowRecipe.TotalIngredientCount)
        {
            Succeed();
        }
    }

    private void ShufflePicker()
    {
        slots = BuildSlots();
        cursor = Random.Range(0, slots.Length);
        RefreshGridUI();

        _shuffleTween?.Kill();
        _pickerFade.alpha = 0.4f;
        _shuffleTween = _pickerFade.DOFade(1f, 0.15f).SetLink(gameObject);
    }

    private void TickTime()
    {
        if (nowRecipe.timeLimit <= 0f)
        {
            return;
        }

        float elapsed = Time.deltaTime;
        _overtime += Mathf.Max(0f, elapsed - timeRemaining);
        timeRemaining = Mathf.Max(0f, timeRemaining - elapsed);
        int lost = Mathf.FloorToInt(_overtime / nowRecipe.decayInterval);
        if (_lostStars != lost)
        {
            _lostStars = lost;
            RefreshGoal();
        }
        RefreshTimeUI();
    }

    private void Succeed()
    {
        int stars = Mathf.Max(0, _earnedStars - _lostStars);
        if (nowRecipe.timeLimit <= 0f || timeRemaining > 0f)
        {
            stars++;
        }
        if (inventory == null || !inventory.TryAddItem(nowRecipe.outputItemID, 1, stars))
        {
            if (inventory != null)
            {
                foreach (GridSlot slot in _dishSlots)
                {
                    if (slot != null)
                    {
                        inventory.TryAddItem(slot.itemID, 1, slot.grade);
                    }
                }
            }
            GameAudio.Play(SoundCue.CookingMiss);
            BeginEnding();
            SystemMessageUI.Show(GetText("STR_Prep_CannotStore"));
            endingRoutine = StartCoroutine(EndingRoutine());
            return;
        }

        GameAudio.Play(SoundCue.CookingSuccess);
        BeginEnding();
        _finishedStars = stars;
        _hasPendingDish = orderBoard != null;
        string result = $"★ {stars}";
        RefreshOrderRows();
        _goalLabel.text = result;

        if (cookingManager?.ShowCompletedItem(nowRecipe.outputItemID, nowRecipe.DisplayText, stars: stars) != true)
        {
            SystemMessageUI.Show(GetText("STR_UI_Plating_Success"));
        }
        endingRoutine = StartCoroutine(EndingRoutine());
    }

    private void BeginEnding()
    {
        phase = Phase.Ending;
        isPlaying = false;
        CancelHold();
        RefreshGridUI();

        if (endingRoutine != null)
            StopCoroutine(endingRoutine);
    }

    private IEnumerator EndingRoutine()
    {
        yield return new WaitForSeconds(resultDisplayDuration);
        endingRoutine = null;

        if (_hasPendingDish)
        {
            cookingManager.HideCompletedItem();
            SetVisible(plateGridRoot, false);
            if (timeGaugeImage != null)
            {
                timeGaugeImage.gameObject.SetActive(false);
            }
            phase = Phase.Serving;
            isPlaying = true;
            aimIndex = Random.Range(0, _menuOrders.Count);
            RefreshOrderRows();
            CreateServeArrow();
            UpdateServeArrow();
            yield break;
        }

        cookingManager?.CloseCooking();
    }

    private void ServeDish()
    {
        CustomerController customer = orderBoard.GetCustomer(_menuOrders[aimIndex]);
        if (customer == null)
        {
            return;
        }

        if (!IsSameDish(_menuOrders[aimIndex].recipe, nowRecipe))
        {
            customer.RejectPlatedDish();
            return;
        }

        _hasPendingDish = false;
        phase = Phase.Ending;
        if (customer.TryServeOrder(_finishedStars))
        {
            cookingManager?.CloseCooking();
            return;
        }

        _hasPendingDish = true;
        phase = Phase.Serving;
    }

    private void CreateServeArrow()
    {
        _serveCanvas = orderListRoot.GetComponentInParent<Canvas>().rootCanvas;
        _canvasRect = (RectTransform)_serveCanvas.transform;
        _worldCamera = Camera.main;
        GameObject arrow = new GameObject("ServeIndicator", typeof(RectTransform));
        arrow.transform.SetParent(_canvasRect, false);
        _serveArrow = arrow.AddComponent<TextMeshProUGUI>();
        _serveArrow.text = "▼";
        _serveArrow.color = CursorColor;
        _serveArrow.fontSize = 24f;
        _serveArrow.alignment = TextAlignmentOptions.Center;
        _serveArrow.raycastTarget = false;
    }

    private void UpdateServeArrow()
    {
        if (_serveArrow == null || _worldCamera == null || _menuOrders.Count == 0)
        {
            return;
        }

        CustomerController customer = orderBoard.GetCustomer(_menuOrders[aimIndex]);
        if (customer != null)
        {
            Vector3 position = customer.transform.position + Vector3.up;
            Vector2 screen = _worldCamera.WorldToScreenPoint(position);
            Camera eventCamera = _serveCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _serveCanvas.worldCamera;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, screen, eventCamera, out Vector2 local))
            {
                _serveArrow.rectTransform.anchoredPosition = local;
            }
        }
    }

    private void DiscardPlate()
    {
        if (_placedCount > 0)
        {
            SystemMessageUI.Show(GetText("STR_UI_Plating_Discarded"));
        }
    }

    private void ResetPlayState()
    {
        KillFeedbackTweens();
        CancelHold();

        if (_serveArrow != null)
        {
            Destroy(_serveArrow.gameObject);
            _serveArrow = null;
        }
        nowRecipe = null;
        slots = null;
        holding = false;
        holdTimer = 0f;
        timeRemaining = 0f;
        if (_held != null)
        {
            inventory?.TryAddItem(_held.itemID, 1, _held.grade);
        }
        _held = null;
        _activeOrder = null;
        _placedCounts.Clear();
        _placedCount = 0;
        _earnedStars = 0;
        _lostStars = 0;
        _overtime = 0f;

        if (boardImage != null)
            boardImage.color = Color.white;
    }

    // ───────────────────────── UI ─────────────────────────

    private void RefreshGridUI()
    {
        if (slots == null)
            return;

        for (int i = 0; i < cells.Count && i < slots.Length; i++)
        {
            GridSlot slot = slots[i];
            PlatingCellView cell = cells[i];

            SetIcon(cell, slot.itemID, 1f);
            cell.Label.text = $"★{slot.grade} ×{inventory.GetCount(slot.itemID, slot.grade)}";
            cell.SetCheck(false);
            ApplyCursor(cell, phase == Phase.Select && _held == null && i == cursor);
        }

        for (int i = 0; i < _dishCells.Count; i++)
        {
            GridSlot placed = _dishSlots[i];
            PlatingCellView cell = _dishCells[i];
            bool aimed = phase == Phase.Select && _held != null && i == _dishCursor;
            SetIcon(cell, placed?.itemID ?? _guides[i], placed != null ? 1f : GuideAlpha);
            cell.Label.text = placed == null ? string.Empty : $"★{placed.grade}";
            cell.SetCheck(placed != null && placed.itemID == _guides[i]);
            ApplyCursor(cell, aimed);
        }

        GridSlot selection = _held ?? slots[cursor];
        _selectionLabel.text = phase == Phase.Select
            ? $"{GetItemName(selection.itemID)}  ★{selection.grade}"
            : string.Empty;
        RefreshGoal();
        RefreshOrderRows();
    }

    private void RefreshGoal()
    {
        string ingredients = string.Join("  ·  ", nowRecipe.ingredients.Select(ingredient =>
        {
            _placedCounts.TryGetValue(ingredient.itemID, out int placed);
            return $"{GetItemName(ingredient.itemID)} {placed}/{ingredient.count}";
        }));
        _goalLabel.text = $"★ {Mathf.Max(0, _earnedStars - _lostStars)}   {ingredients}";
    }

    private void PrepareBoard()
    {
        if (_pickerRoot != null)
        {
            return;
        }

        GridLayoutGroup oldGrid = plateGridRoot.GetComponent<GridLayoutGroup>();
        if (oldGrid != null)
        {
            oldGrid.enabled = false;
        }

        _pickerRoot = CreateBoardRegion("IngredientGrid", new Vector2(0f, 0.1f), new Vector2(0.55f, 0.85f));
        _dishRoot = CreateBoardRegion("DishGrid", new Vector2(0.55f, 0.1f), new Vector2(1f, 0.85f));
        RectTransform goal = CreateBoardRegion("GoalLabel", new Vector2(0f, 0.85f), Vector2.one);
        _goalLabel = goal.gameObject.AddComponent<TextMeshProUGUI>();
        _goalLabel.fontSize = 16f;
        _goalLabel.alignment = TextAlignmentOptions.Center;
        _goalLabel.color = RowTextColor;
        _goalLabel.raycastTarget = false;

        _pickerFade = _pickerRoot.gameObject.AddComponent<CanvasGroup>();
        RectTransform selection = CreateBoardRegion("SelectedIngredientLabel", Vector2.zero, new Vector2(1f, 0.1f));
        _selectionLabel = selection.gameObject.AddComponent<TextMeshProUGUI>();
        _selectionLabel.fontSize = 16f;
        _selectionLabel.alignment = TextAlignmentOptions.Center;
        _selectionLabel.color = RowTextColor;
        _selectionLabel.raycastTarget = false;

        GameObject holdObject = new GameObject("HoldGauge", typeof(RectTransform), typeof(Image));
        _holdGauge = holdObject.GetComponent<RectTransform>();
        _holdGauge.SetParent(_pickerRoot, false);
        _holdGauge.anchorMin = Vector2.zero;
        _holdGauge.anchorMax = Vector2.zero;
        _holdGauge.offsetMin = Vector2.zero;
        _holdGauge.offsetMax = new Vector2(0f, 3f);
        Image holdImage = holdObject.GetComponent<Image>();
        holdImage.color = CursorColor;
        holdImage.raycastTarget = false;
        holdObject.SetActive(false);
    }

    private RectTransform CreateBoardRegion(string regionName, Vector2 anchorMin, Vector2 anchorMax)
    {
        GameObject region = new GameObject(regionName, typeof(RectTransform));
        RectTransform rect = region.GetComponent<RectTransform>();
        rect.SetParent(plateGridRoot, false);
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        return rect;
    }

    private void RefreshTimeUI()
    {
        if (timeGaugeImage == null || nowRecipe == null)
            return;

        timeGaugeImage.fillAmount = nowRecipe.timeLimit > 0f ? timeRemaining / nowRecipe.timeLimit : 1f;
    }

    // 커서 프레임 이미지가 있으면 프레임을 켜고, 없으면 배경색으로 표시한다
    private static void ApplyCursor(PlatingCellView cell, bool isCursor)
    {
        cell.SetCursor(isCursor);
        cell.Background.color = isCursor && !cell.HasCursorFrame ? CursorColor : CellColor;
    }

    private void PlayWrongFeedback(int cellIndex)
    {
        ClearWrongFeedback();

        if (plateGridRoot != null)
        {
            shakeTween = plateGridRoot.DOShakeAnchorPos(shakeDuration, shakeStrength, shakeVibrato).SetLink(gameObject);
        }

        flashSequence = DOTween.Sequence().SetLink(gameObject);
        if (boardImage != null)
        {
            boardImage.color = MistakeColor;
            flashSequence.Join(boardImage.DOColor(Color.white, wrongFlashDuration));
        }
        if (cellIndex >= 0 && cellIndex < cells.Count)
        {
            Image cellBackground = cells[cellIndex].Background;
            cellBackground.color = MistakeColor;
            cells[cellIndex].PlayWrong(wrongFlashDuration);
            flashSequence.Join(cellBackground.DOColor(CellColor, wrongFlashDuration));
        }
    }

    // 흔들림 도중에 끝나도 격자가 제자리로 돌아오도록 완료 처리(complete)로 정리한다
    private void KillFeedbackTweens()
    {
        _shuffleTween?.Kill(true);
        _shuffleTween = null;
        ClearWrongFeedback();
    }

    private void ClearWrongFeedback()
    {
        if (shakeTween != null && shakeTween.IsActive())
            shakeTween.Kill(true);
        shakeTween = null;

        if (flashSequence != null && flashSequence.IsActive())
            flashSequence.Kill();
        flashSequence = null;
    }

    private void SetIcon(PlatingCellView cell, string itemID, float alpha)
    {
        Sprite sprite = GetIconSprite(itemID);
        cell.Icon.sprite = sprite;
        cell.Icon.color = new Color(1f, 1f, 1f, alpha);
        cell.Icon.gameObject.SetActive(sprite != null);
    }

    private Sprite GetIconSprite(string itemID)
    {
        if (string.IsNullOrEmpty(itemID))
        {
            return null;
        }

        if (iconCache.TryGetValue(itemID, out Sprite cached))
            return cached;

        Sprite sprite = null;
        if (itemID == waterItemID)
        {
            sprite = waterSprite;
        }
        else if (dataManager != null && dataManager.dataStorage?.ItemData != null
            && dataManager.dataStorage.ItemData.TryGetValue(itemID, out DataStorage.Item item))
        {
            sprite = ItemIcon.LoadIconSprite(item.ICONPATH);
        }

        iconCache[itemID] = sprite;
        return sprite;
    }

    private string GetText(string bbStringId)
    {
        return dataManager != null ? dataManager.dataStorage.GetBBStringText(bbStringId) : bbStringId;
    }

    private string GetItemName(string itemID)
    {
        if (itemID == waterItemID)
            return "물";

        if (IngredientPreparation.TryGetRecipe(dataManager != null ? dataManager.dataStorage : null, itemID,
            out DataStorage.Recipe_Interaction preparation))
        {
            return GetText(preparation.DESC);
        }

        if (dataManager != null && dataManager.dataStorage?.ItemData != null
            && dataManager.dataStorage.ItemData.TryGetValue(itemID, out DataStorage.Item item))
        {
            return string.IsNullOrEmpty(item.DISPLAY_NAME) ? item.NAME : GetText(item.DISPLAY_NAME);
        }

        return itemID;
    }

    // ───────────────────────── UI 생성 헬퍼 ─────────────────────────

    private static void SetVisible(RectTransform root, bool visible)
    {
        if (root != null)
            root.gameObject.SetActive(visible);
    }

    private void BuildGrid(RectTransform root, int size, List<PlatingCellView> targetCells)
    {
        foreach (PlatingCellView cell in targetCells)
        {
            cell.gameObject.SetActive(false);
            Destroy(cell.gameObject);
        }
        targetCells.Clear();

        if (root == null)
            return;

        GridLayoutGroup grid = root.GetComponent<GridLayoutGroup>();
        if (grid == null)
            grid = root.gameObject.AddComponent<GridLayoutGroup>();
        float fit = Mathf.Min(root.rect.width, root.rect.height) / size - 4f;
        float fittedCellSize = Mathf.Min(cellSize, Mathf.Max(12f, fit));
        grid.cellSize = new Vector2(fittedCellSize, fittedCellSize);
        grid.spacing = new Vector2(4f, 4f);
        grid.startCorner = GridLayoutGroup.Corner.UpperLeft;
        grid.startAxis = GridLayoutGroup.Axis.Horizontal;
        grid.childAlignment = TextAnchor.MiddleCenter;
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = size;

        for (int i = 0; i < size * size; i++)
        {
            PlatingCellView cell = CreateCell(root, cellPrefab);
            cell.gameObject.name = $"PlatingCell_{i + 1:00}";
            targetCells.Add(cell);
        }
    }

    private void EnsureVerticalLayout(RectTransform root)
    {
        VerticalLayoutGroup layout = root.GetComponent<VerticalLayoutGroup>();
        if (layout == null)
            layout = root.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset((int)orderListPadding.x, (int)orderListPadding.z, (int)orderListPadding.y, (int)orderListPadding.w);
        layout.spacing = 4f;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
    }

    private PlatingCellView CreateCell(RectTransform parent, PlatingCellView prefab)
    {
        if (prefab != null)
        {
            return Instantiate(prefab, parent, false);
        }

        GameObject root = new GameObject("PlatingCell", typeof(RectTransform), typeof(Image));
        root.transform.SetParent(parent, false);

        Image background = root.GetComponent<Image>();
        background.color = CellColor;

        GameObject iconObject = new GameObject("Icon", typeof(RectTransform), typeof(Image));
        iconObject.transform.SetParent(root.transform, false);
        RectTransform iconRect = iconObject.GetComponent<RectTransform>();
        iconRect.anchorMin = new Vector2(0.1f, 0.1f);
        iconRect.anchorMax = new Vector2(0.9f, 0.9f);
        iconRect.offsetMin = Vector2.zero;
        iconRect.offsetMax = Vector2.zero;
        Image icon = iconObject.GetComponent<Image>();
        icon.preserveAspect = true;
        icon.raycastTarget = false;
        icon.gameObject.SetActive(false);

        GameObject labelObject = new GameObject("Label", typeof(RectTransform));
        labelObject.transform.SetParent(root.transform, false);
        RectTransform labelRect = labelObject.GetComponent<RectTransform>();
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = Vector2.zero;
        labelRect.offsetMax = Vector2.zero;
        TextMeshProUGUI label = labelObject.AddComponent<TextMeshProUGUI>();
        label.fontSize = 12f;
        label.alignment = TextAlignmentOptions.Bottom;
        label.color = RowTextColor;
        label.raycastTarget = false;
        label.text = string.Empty;

        PlatingCellView view = root.AddComponent<PlatingCellView>();
        view.Setup(background, icon, label);
        return view;
    }

    // ───────────────────────── 유틸 ─────────────────────────

    // up/down 은 같은 열, left/right 는 같은 행 안에서 반대편 끝으로 순환 (다음 행으로 넘어가지 않음)
    private static int MoveCursor(int current, int size, Vector2Int dir)
    {
        int col = current % size;
        int row = current / size;
        col = (col + dir.x + size) % size;
        row = (row - dir.y + size) % size;
        return row * size + col;
    }

    private static void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    // ───────────────────────── 임시 테스트 데이터 ─────────────────────────

    private void LoadTestOrders()
    {
        orders.Clear();

        List<PlatingRecipe> source = testOrders;
        if ((source == null || source.Count == 0) && useDataOrdersIfEmpty)
            source = BuildRecipesFromData();

        if (source == null)
            return;

        foreach (PlatingRecipe recipe in source)
            orders.Add(new PlatingOrder(recipe));
    }

    // 식당 운영이 주문을 발행하기 전까지 Recipe_Combine 에서 무작위로 몇 개를 주문서로 쓴다
    private List<PlatingRecipe> BuildRecipesFromData()
    {
        Dictionary<string, DataStorage.Recipe_Combine> table = dataManager != null ? dataManager.dataStorage?.Recipe_CombineData : null;
        if (table == null || table.Count == 0)
        {
            Debug.LogWarning("PlatingComponent: Recipe_Combine 데이터가 없어 주문을 만들 수 없습니다. testOrders 를 직접 채워주세요.");
            return null;
        }

        List<DataStorage.Recipe_Combine> rows = table.Values.ToList();
        Shuffle(rows);

        List<PlatingRecipe> recipes = new List<PlatingRecipe>();
        foreach (DataStorage.Recipe_Combine row in rows.Take(dataOrderCount))
        {
            PlatingRecipe recipe = ToPlatingRecipe(row);
            if (recipe != null)
            {
                recipes.Add(recipe);
            }
        }
        return recipes;
    }

    private PlatingRecipe ToPlatingRecipe(DataStorage.Recipe_Combine row)
    {
        PlatingRecipe recipe = PlatingRecipe.FromRecipeRow(row, defaultTimeLimit, defaultMistakePenalty);
        return recipe.ApplySettings(dataManager?.dataStorage) ? recipe : null;
    }

    // 테스트용: 주문에 필요한 재료를 인벤토리에 지급
    private void GrantTestIngredients()
    {
        if (inventory == null)
            return;

        foreach (PlatingOrder order in orders)
        {
            foreach (string itemID in order.recipe.DistinctItemIDs)
            {
                inventory.AddItem(itemID, 3);
            }
        }
    }
}
