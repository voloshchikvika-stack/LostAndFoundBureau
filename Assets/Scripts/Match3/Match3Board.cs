using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using LostAndFound.Cases;
using LostAndFound.Core;
using LostAndFound.Mobile;

namespace LostAndFound.Match3
{
    public class Match3Board : MonoBehaviour
    {
        [Header("Board")]
        [SerializeField] private int width = 8;
        [SerializeField] private int height = 8;
        [SerializeField] private float cellSize = 1.05f;

        [Header("Level Goal")]
        [SerializeField] private int maxMoves = 20;
        [SerializeField] private int targetType = 0;
        [SerializeField] private int targetCount = 15;

        [Header("Timing")]
        [SerializeField] private float swapDuration = 0.16f;
        [SerializeField] private float fallDuration = 0.18f;
        [SerializeField] private float clearDelay = 0.12f;

        private Match3Piece[,] pieces;
        private Match3Piece selectedPiece;
        private Sprite[] pieceSprites;
        private Texture2D[] pieceTextures;
        private Camera mainCamera;
        private bool inputLocked;
        private bool gameEnded;
        private bool levelWon;
        private bool finishFlowStarted;
        private int score;
        private int moves;
        private int collectedTarget;
        private bool bombsEnabled;
        private bool planesEnabled;
        private bool rocketsEnabled;
        private bool colorClearEnabled;
        private string selectedInventoryBooster;

        // Mobile input: a short touch is still a tap, while dragging far
        // enough swaps the touched piece directly with its neighbour.
        private bool pointerGestureActive;
        private Vector2 pointerStartScreen;
        private Match3Piece pointerStartPiece;

        private Sprite rocketHorizontalBonusSprite;
        private Sprite rocketVerticalBonusSprite;
        private Sprite planeBonusSprite;
        private Sprite bombBonusSprite;
        private Sprite colorClearBonusSprite;

        private Texture2D hudCardTexture;
        private Texture2D hudCardStrongTexture;
        private Texture2D overlayTexture;
        private Texture2D resultCardTexture;
        private Texture2D boardPanelTexture;
        private GameObject runtimeBackground;
        private GameObject runtimeBoardPanel;

        private readonly string[] pieceNames =
        {
            "Следы",
            "Ключ",
            "Карта",
            "Папка",
            "Бирка",
            "Лупа"
        };

        // Если в Assets/Resources/Match3/Pieces лежат PNG с этими именами,
        // игра автоматически использует их вместо встроенных временных иконок.
        private readonly string[] pieceResourceNames =
        {
            "New_Footprints_Purple",
            "New_Key_Green",
            "New_Map_Yellow",
            "New_Folder_Red",
            "New_Tag_Orange",
            "New_Magnifier_Blue"
        };

        private readonly Color[] palette =
        {
            new Color(0.95f, 0.35f, 0.42f),
            new Color(0.31f, 0.66f, 0.96f),
            new Color(0.42f, 0.82f, 0.53f),
            new Color(0.98f, 0.73f, 0.28f),
            new Color(0.67f, 0.46f, 0.93f),
            new Color(0.96f, 0.49f, 0.77f)
        };

        private float StartX => -(width - 1) * cellSize * 0.5f;
        private float StartY => -(height - 1) * cellSize * 0.5f;
        private int MovesLeft => Mathf.Max(0, maxMoves - moves);

        private void Start()
        {
            CaseSession.EnsureInitialized();

            Match3LevelDefinition level = CaseSession.CurrentLevel;
            if (level != null)
            {
                maxMoves = level.Moves;
                targetType = level.TargetType;
                targetCount = level.TargetCount;
                bombsEnabled = level.BombsEnabled;
                planesEnabled = level.PlanesEnabled;
                rocketsEnabled = level.RocketsEnabled;
                colorClearEnabled = level.ColorClearEnabled;
            }

            if (BureauEconomy.SpecialCaseActive)
            {
                // Special clients are the skill check at the end of a
                // reputation cycle: fewer moves and a larger collection goal.
                maxMoves = Mathf.Max(12, maxMoves - 2);
                targetCount += 4;

                // By the time a special case appears, all field-created
                // power-ups are available even if the underlying authored
                // level was one of the early tutorial definitions.
                bombsEnabled = true;
                planesEnabled = true;
                rocketsEnabled = true;
                colorClearEnabled = true;
            }

            pieces = new Match3Piece[width, height];
            targetType = Mathf.Clamp(targetType, 0, palette.Length - 1);

            DisablePrototypeCanvas();
            ConfigureCamera();
            CreateRuntimeVisuals();
            CreateBoardWithoutStartingMatches();
            ApplyPregameBoosters();
        }

        private void ApplyPregameBoosters()
        {
            CaseSession.ConsumePregameBoosters(
                out bool addBomb,
                out bool addPlane,
                out bool addColorClear);

            if (!addBomb && !addPlane && !addColorClear)
                return;

            List<Match3Piece> candidates = new List<Match3Piece>();

            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    Match3Piece piece = pieces[column, row];
                    if (piece != null && !piece.IsBonus)
                        candidates.Add(piece);
                }
            }

            void Place(Match3BonusKind kind)
            {
                if (candidates.Count == 0)
                    return;

                int index = Random.Range(0, candidates.Count);
                Match3Piece piece = candidates[index];
                candidates.RemoveAt(index);

                piece.SetBonus(
                    kind,
                    GetBonusSprite(kind),
                    cellSize * 0.90f);
            }

            if (addBomb)
                Place(Match3BonusKind.Bomb);

            if (addPlane)
                Place(Match3BonusKind.Plane);

            if (addColorClear)
                Place(Match3BonusKind.ColorClear);
        }

        private void Update()
        {
            if (GameSettingsManager.IsSettingsOpen)
            {
                pointerGestureActive = false;
                return;
            }

            if (inputLocked || gameEnded)
            {
                pointerGestureActive = false;
                return;
            }

            if (TryGetPointerDown(out Vector2 screenPosition))
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                // Debug panel lives above the board and must not click pieces.
                if (BureauDebugPanel.IsPointerOverPanel(screenPosition))
                    return;
#endif
                if (IsPointerOverInventory(screenPosition))
                    return;

                pointerGestureActive = true;
                pointerStartScreen = screenPosition;
                pointerStartPiece = GetPieceAtScreenPosition(screenPosition);
                return;
            }

            if (!pointerGestureActive ||
                !TryGetPointerUp(out Vector2 releasePosition))
                return;

            pointerGestureActive = false;

            Vector2 delta = releasePosition - pointerStartScreen;

            if (string.IsNullOrEmpty(selectedInventoryBooster) &&
                pointerStartPiece != null &&
                delta.magnitude >= MobileLayout.SwipeThreshold)
            {
                HandleSwipe(pointerStartPiece, delta);
                return;
            }

            // A short touch behaves exactly like the old click controls,
            // preserving tap-tap swapping and power-up activation.
            HandlePointer(pointerStartScreen);
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public bool DebugSkipAndGrantClue()
        {
            if ((finishFlowStarted && levelWon) || CaseSession.CurrentCase == null ||
                CaseSession.CompletedClues >= CaseSession.CurrentCase.RequiredClues)
                return false;

            // An in-flight swap or a loss countdown must not overwrite the
            // skipped result or trigger a duplicate scene transition.
            StopAllCoroutines();
            inputLocked = true;
            gameEnded = true;
            levelWon = true;
            finishFlowStarted = true;
            collectedTarget = targetCount;
            DeselectCurrent();

            // Reuse the same persisted clue + popup as a normal win.
            CaseSession.CompleteCurrentSearch();
            SceneManager.LoadScene("SampleScene");
            return true;
        }
#endif

        private void DisablePrototypeCanvas()
        {
            GameObject prototypeCanvas = GameObject.Find("Canvas");
            if (prototypeCanvas != null)
                prototypeCanvas.SetActive(false);
        }

        private void CreateRuntimeVisuals()
        {
            pieceSprites = new Sprite[palette.Length];
            pieceTextures = new Texture2D[palette.Length];

            for (int i = 0; i < palette.Length; i++)
            {
                string resourcePath = $"Match3/Pieces/{pieceResourceNames[i]}";
                Sprite customPiece = Resources.Load<Sprite>(resourcePath);

                // Also support PNGs imported as Default textures, so newly
                // synced artwork works even before Sprite import adjustments.
                if (customPiece == null)
                {
                    Texture2D customTexture = Resources.Load<Texture2D>(resourcePath);
                    if (customTexture != null)
                        customPiece = Sprite.Create(
                            customTexture,
                            new Rect(0f, 0f, customTexture.width, customTexture.height),
                            new Vector2(0.5f, 0.5f),
                            100f);
                }

                if (customPiece != null)
                {
                    pieceSprites[i] = customPiece;
                    pieceTextures[i] = customPiece.texture;
                }
                else
                {
                    pieceSprites[i] = Match3VisualFactory.CreateTokenSprite(
                        palette[i],
                        i,
                        out pieceTextures[i]);
                }
            }

            rocketHorizontalBonusSprite =
                Resources.Load<Sprite>("Match3/Bonuses/RocketHorizontal");
            if (rocketHorizontalBonusSprite == null)
                rocketHorizontalBonusSprite = Match3VisualFactory.CreateBonusSprite(
                    Match3BonusKind.RocketHorizontal, out _);

            rocketVerticalBonusSprite =
                Resources.Load<Sprite>("Match3/Bonuses/RocketVertical");
            if (rocketVerticalBonusSprite == null)
                rocketVerticalBonusSprite = Match3VisualFactory.CreateBonusSprite(
                    Match3BonusKind.RocketVertical, out _);

            planeBonusSprite = Resources.Load<Sprite>("Match3/Bonuses/Plane");
            if (planeBonusSprite == null)
                planeBonusSprite = Match3VisualFactory.CreateBonusSprite(Match3BonusKind.Plane, out _);

            bombBonusSprite = Resources.Load<Sprite>("Match3/Bonuses/Bomb");
            if (bombBonusSprite == null)
                bombBonusSprite = Match3VisualFactory.CreateBonusSprite(Match3BonusKind.Bomb, out _);

            colorClearBonusSprite = Resources.Load<Sprite>("Match3/Bonuses/ColorClear");
            if (colorClearBonusSprite == null)
                colorClearBonusSprite = Match3VisualFactory.CreateBonusSprite(Match3BonusKind.ColorClear, out _);

            hudCardTexture = Match3VisualFactory.CreateRoundedTexture(
                new Color(0.10f, 0.15f, 0.22f, 0.94f), 64, 16);

            hudCardStrongTexture = Match3VisualFactory.CreateRoundedTexture(
                new Color(0.16f, 0.23f, 0.32f, 0.98f), 64, 16);

            resultCardTexture = Match3VisualFactory.CreateRoundedTexture(
                new Color(0.10f, 0.15f, 0.22f, 0.98f), 96, 24);

            overlayTexture = Match3VisualFactory.CreateSolidTexture(
                new Color(0.01f, 0.02f, 0.035f, 0.68f));

            boardPanelTexture = Match3VisualFactory.CreateSolidTexture(
                new Color(0.03f, 0.05f, 0.08f, 0.52f));

            CreateBackground();
            CreateBoardPanel();
        }

        private void CreateBackground()
        {
            runtimeBackground = new GameObject("RuntimeBackground");
            SpriteRenderer renderer = runtimeBackground.AddComponent<SpriteRenderer>();
            renderer.sortingOrder = -100;

            Sprite customBackground = Resources.Load<Sprite>("Match3/Background");
            Sprite backgroundSprite;

            if (customBackground != null)
            {
                backgroundSprite = customBackground;
            }
            else
            {
                backgroundSprite = Match3VisualFactory.CreateGradientBackgroundSprite(out _);
            }

            renderer.sprite = backgroundSprite;
            runtimeBackground.transform.position = new Vector3(0f, 0f, 5f);

            float visibleHeight = mainCamera.orthographicSize * 2f;
            float visibleWidth = visibleHeight * mainCamera.aspect;

            Vector2 spriteSize = backgroundSprite.bounds.size;
            float scale = Mathf.Max(
                visibleWidth / Mathf.Max(0.01f, spriteSize.x),
                visibleHeight / Mathf.Max(0.01f, spriteSize.y));

            runtimeBackground.transform.localScale = Vector3.one * scale;
        }

        private void CreateBoardPanel()
        {
            runtimeBoardPanel = new GameObject("BoardPanel");
            SpriteRenderer renderer = runtimeBoardPanel.AddComponent<SpriteRenderer>();
            renderer.sortingOrder = -10;

            Sprite panelSprite = Sprite.Create(
                boardPanelTexture,
                new Rect(0f, 0f, 1f, 1f),
                new Vector2(0.5f, 0.5f),
                1f);

            renderer.sprite = panelSprite;
            runtimeBoardPanel.transform.position = new Vector3(0f, 0f, 1f);
            runtimeBoardPanel.transform.localScale = new Vector3(
                width * cellSize + 0.7f,
                height * cellSize + 0.7f,
                1f);
        }

        private bool TryGetPointerDown(out Vector2 screenPosition)
        {
            // Prefer real touchscreen input on phones/tablets. Mouse remains
            // available in the Editor for normal desktop testing.
            if (Touchscreen.current != null &&
                Touchscreen.current.primaryTouch.press.wasPressedThisFrame)
            {
                screenPosition =
                    Touchscreen.current.primaryTouch.position.ReadValue();
                return true;
            }

            if (Mouse.current != null &&
                Mouse.current.leftButton.wasPressedThisFrame)
            {
                screenPosition = Mouse.current.position.ReadValue();
                return true;
            }

            screenPosition = default;
            return false;
        }

        private bool TryGetPointerUp(out Vector2 screenPosition)
        {
            if (Touchscreen.current != null &&
                Touchscreen.current.primaryTouch.press.wasReleasedThisFrame)
            {
                screenPosition =
                    Touchscreen.current.primaryTouch.position.ReadValue();
                return true;
            }

            if (Mouse.current != null &&
                Mouse.current.leftButton.wasReleasedThisFrame)
            {
                screenPosition = Mouse.current.position.ReadValue();
                return true;
            }

            screenPosition = default;
            return false;
        }

        private Match3Piece GetPieceAtScreenPosition(Vector2 screenPosition)
        {
            if (mainCamera == null)
                return null;

            Vector3 world = mainCamera.ScreenToWorldPoint(
                new Vector3(
                    screenPosition.x,
                    screenPosition.y,
                    -mainCamera.transform.position.z));

            int column = Mathf.RoundToInt((world.x - StartX) / cellSize);
            int row = Mathf.RoundToInt((world.y - StartY) / cellSize);

            return IsInside(column, row)
                ? pieces[column, row]
                : null;
        }

        private void HandleSwipe(Match3Piece startPiece, Vector2 delta)
        {
            int column = startPiece.Column;
            int row = startPiece.Row;

            if (Mathf.Abs(delta.x) >= Mathf.Abs(delta.y))
                column += delta.x >= 0f ? 1 : -1;
            else
                row += delta.y >= 0f ? 1 : -1;

            if (!IsInside(column, row))
            {
                HandlePointer(pointerStartScreen);
                return;
            }

            Match3Piece target = pieces[column, row];
            if (target == null)
            {
                HandlePointer(pointerStartScreen);
                return;
            }

            DeselectCurrent();
            StartCoroutine(TrySwap(startPiece, target));
        }

        private void HandlePointer(Vector2 screenPosition)
        {
            if (mainCamera == null)
                return;

            Vector3 world = mainCamera.ScreenToWorldPoint(
                new Vector3(screenPosition.x, screenPosition.y, -mainCamera.transform.position.z));

            int column = Mathf.RoundToInt((world.x - StartX) / cellSize);
            int row = Mathf.RoundToInt((world.y - StartY) / cellSize);

            if (!IsInside(column, row))
                return;

            Match3Piece clicked = pieces[column, row];
            if (clicked == null)
                return;

            if (!string.IsNullOrEmpty(selectedInventoryBooster))
            {
                if (clicked.IsBonus)
                    return;

                string requested = selectedInventoryBooster;
                if (BureauEconomy.TryUseBooster(requested))
                {
                    Match3BonusKind bonus = requested == "Bomb"
                        ? Match3BonusKind.Bomb
                        : requested == "Plane"
                            ? Match3BonusKind.Plane
                            : Match3BonusKind.ColorClear;

                    DeselectCurrent();
                    clicked.SetBonus(bonus, GetBonusSprite(bonus),
                        cellSize * 0.90f);
                }

                selectedInventoryBooster = null;
                return;
            }

            if (selectedPiece == null)
            {
                SelectPiece(clicked);
                return;
            }

            if (clicked == selectedPiece)
            {
                // Rainbow Ball follows Homescapes-style input: it must be
                // swapped with a neighboring regular piece or another power-up.
                if (clicked.IsBonus &&
                    clicked.BonusKind != Match3BonusKind.ColorClear)
                {
                    StartCoroutine(ActivateStandaloneBonus(clicked));
                    return;
                }

                DeselectCurrent();
                return;
            }

            if (AreAdjacent(selectedPiece, clicked))
            {
                StartCoroutine(TrySwap(selectedPiece, clicked));
                return;
            }

            SelectPiece(clicked);
        }

        private void SelectPiece(Match3Piece piece)
        {
            if (selectedPiece != null)
                selectedPiece.SetSelected(false);

            selectedPiece = piece;
            selectedPiece.SetSelected(true);
        }

        private void DeselectCurrent()
        {
            if (selectedPiece != null)
                selectedPiece.SetSelected(false);

            selectedPiece = null;
        }

        private bool AreAdjacent(Match3Piece a, Match3Piece b)
        {
            int distance = Mathf.Abs(a.Column - b.Column) + Mathf.Abs(a.Row - b.Row);
            return distance == 1;
        }

        private IEnumerator TrySwap(Match3Piece first, Match3Piece second)
        {
            inputLocked = true;
            DeselectCurrent();

            bool firstWasBonus = first.IsBonus;
            bool secondWasBonus = second.IsBonus;
            Match3BonusKind firstKind = first.BonusKind;
            Match3BonusKind secondKind = second.BonusKind;
            int firstTypeBeforeSwap = first.Type;
            int secondTypeBeforeSwap = second.Type;

            yield return SwapAndAnimate(first, second, swapDuration);

            if (firstWasBonus && secondWasBonus)
            {
                GameSettingsManager.PlayBonus();
                moves++;
                yield return ResolveBonusCombination(
                    first, second, firstKind, secondKind);
                FinishMoveOrContinue();
                yield break;
            }

            if (firstWasBonus || secondWasBonus)
            {
                GameSettingsManager.PlayBonus();
                moves++;

                HashSet<Match3Piece> affected = new HashSet<Match3Piece>();

                if (firstWasBonus)
                    AddBonusEffect(first, secondTypeBeforeSwap, affected);

                if (secondWasBonus)
                    AddBonusEffect(second, firstTypeBeforeSwap, affected);

                ClearMatches(affected);
                yield return new WaitForSeconds(clearDelay);
                yield return CollapseColumns();
                yield return RefillBoard();
                yield return ResolveBoard(FindAllMatches());

                FinishMoveOrContinue();
                yield break;
            }

            HashSet<Match3Piece> planeSquare = planesEnabled
                ? FindPlaneSquare(first, second)
                : null;

            HashSet<Match3Piece> matches = FindAllMatches();

            if (matches.Count == 0 &&
                (planeSquare == null || planeSquare.Count == 0))
            {
                yield return SwapAndAnimate(first, second, swapDuration);
                GameSettingsManager.PlayInvalid();
                inputLocked = false;
                yield break;
            }

            moves++;

            Match3Piece bonusHost = null;
            Match3BonusKind bonusKind = Match3BonusKind.None;
            HashSet<Match3Piece> clearSet = matches;

            Match3Piece colorHost = colorClearEnabled
                ? FindFiveLineHost(first, second)
                : null;
            Match3Piece bombHost = bombsEnabled
                ? FindBombHost(first, second)
                : null;

            Match3BonusKind rocketKind = Match3BonusKind.None;
            Match3Piece rocketHost = null;
            if (rocketsEnabled)
                rocketHost = FindRocketHost(first, second, out rocketKind);

            if (colorHost != null)
            {
                bonusHost = colorHost;
                bonusKind = Match3BonusKind.ColorClear;
            }
            else if (bombHost != null)
            {
                bonusHost = bombHost;
                bonusKind = Match3BonusKind.Bomb;
            }
            else if (rocketHost != null)
            {
                bonusHost = rocketHost;
                bonusKind = rocketKind;
            }
            else if (planeSquare != null && planeSquare.Count == 4)
            {
                bonusHost = planeSquare.Contains(first) ? first : second;
                bonusKind = Match3BonusKind.Plane;
                clearSet = planeSquare;
            }

            if (bonusHost != null && bonusKind != Match3BonusKind.None)
            {
                GameSettingsManager.PlayBonus();
                ClearMatches(clearSet, bonusHost);
                bonusHost.SetBonus(
                    bonusKind,
                    GetBonusSprite(bonusKind),
                    cellSize * 0.90f);

                yield return new WaitForSeconds(clearDelay);
                yield return CollapseColumns();
                yield return RefillBoard();
                yield return ResolveBoard(FindAllMatches());
            }
            else
            {
                yield return ResolveBoard(matches);
            }

            FinishMoveOrContinue();
        }

        private IEnumerator ActivateStandaloneBonus(Match3Piece bonus)
        {
            inputLocked = true;
            DeselectCurrent();
            GameSettingsManager.PlayBonus();
            moves++;

            HashSet<Match3Piece> affected = new HashSet<Match3Piece>();
            AddBonusEffect(bonus, -1, affected);
            ClearMatches(affected);

            yield return new WaitForSeconds(clearDelay);
            yield return CollapseColumns();
            yield return RefillBoard();
            yield return ResolveBoard(FindAllMatches());

            FinishMoveOrContinue();
        }

        private void FinishMoveOrContinue()
        {
            CheckEndConditions();

            if (gameEnded && !finishFlowStarted)
            {
                finishFlowStarted = true;
                StartCoroutine(FinishLevelFlow());
                return;
            }

            inputLocked = false;
        }

        private IEnumerator ResolveBoard(HashSet<Match3Piece> matches)
        {
            while (matches.Count > 0)
            {
                ClearMatches(matches);
                yield return new WaitForSeconds(clearDelay);

                yield return CollapseColumns();
                yield return RefillBoard();

                matches = FindAllMatches();
            }
        }

        private IEnumerator SwapAndAnimate(Match3Piece a, Match3Piece b, float duration)
        {
            int aColumn = a.Column;
            int aRow = a.Row;
            int bColumn = b.Column;
            int bRow = b.Row;

            pieces[aColumn, aRow] = b;
            pieces[bColumn, bRow] = a;

            a.SetCoordinates(bColumn, bRow);
            b.SetCoordinates(aColumn, aRow);

            StartCoroutine(a.MoveTo(WorldPosition(a.Column, a.Row), duration));
            StartCoroutine(b.MoveTo(WorldPosition(b.Column, b.Row), duration));

            yield return new WaitForSeconds(duration);
        }

        private void ClearMatches(HashSet<Match3Piece> matches, Match3Piece preserve = null)
        {
            int cleared = 0;

            foreach (Match3Piece piece in matches)
            {
                if (piece == null || piece == preserve)
                    continue;

                int column = piece.Column;
                int row = piece.Row;

                if (IsInside(column, row) && pieces[column, row] == piece)
                    pieces[column, row] = null;

                score += 100;

                if (piece.Type == targetType)
                    collectedTarget++;

                cleared++;
                Destroy(piece.gameObject);
            }

            if (cleared > 0)
                GameSettingsManager.PlayMatch();
        }

        private IEnumerator ResolveBonusCombination(
            Match3Piece first,
            Match3Piece second,
            Match3BonusKind firstKind,
            Match3BonusKind secondKind)
        {
            HashSet<Match3Piece> affected = new HashSet<Match3Piece>();
            HashSet<Match3Piece> comboPieces =
                new HashSet<Match3Piece> { first, second };

            affected.Add(first);
            affected.Add(second);

            int centerColumn = first.Column;
            int centerRow = first.Row;

            bool firstRainbow = firstKind == Match3BonusKind.ColorClear;
            bool secondRainbow = secondKind == Match3BonusKind.ColorClear;

            if (firstRainbow && secondRainbow)
            {
                AddAllPieces(affected);
            }
            else if (firstRainbow || secondRainbow)
            {
                Match3Piece other = firstRainbow ? second : first;
                Match3BonusKind otherKind = firstRainbow ? secondKind : firstKind;
                int typeToTransform = FindMostCommonType();

                List<Match3Piece> transformed =
                    TransformPiecesOfTypeToBonus(typeToTransform, otherKind);

                // Briefly show the conversion before everything activates.
                yield return new WaitForSeconds(0.18f);

                AddRawBonusEffect(other, -1, affected);

                foreach (Match3Piece piece in transformed)
                    affected.Add(piece);

                ExpandChainedBonuses(affected, comboPieces);
            }
            else if (IsRocket(firstKind) && IsRocket(secondKind))
            {
                // Homescapes: one complete row + one complete column,
                // regardless of the original rocket directions.
                AddRow(centerRow, affected);
                AddColumn(centerColumn, affected);
                ExpandChainedBonuses(affected, comboPieces);
            }
            else if (firstKind == Match3BonusKind.Bomb &&
                     secondKind == Match3BonusKind.Bomb)
            {
                // Base bomb radius is 2 cells. Double-bomb doubles it.
                AddBombArea(centerColumn, centerRow, affected, 4);
                ExpandChainedBonuses(affected, comboPieces);
            }
            else if ((firstKind == Match3BonusKind.Bomb && IsRocket(secondKind)) ||
                     (secondKind == Match3BonusKind.Bomb && IsRocket(firstKind)))
            {
                // Three horizontal rows + three vertical columns.
                AddTripleCross(centerColumn, centerRow, affected);
                ExpandChainedBonuses(affected, comboPieces);
            }
            else if (firstKind == Match3BonusKind.Plane &&
                     secondKind == Match3BonusKind.Plane)
            {
                AddPlaneTakeoff(centerColumn, centerRow, affected);

                foreach (Match3Piece target in FindPlaneTargets(
                    3, centerColumn, centerRow))
                {
                    // The three planes fly to three different targets.
                    // Neighbor clearing happens at takeoff, while each target
                    // tile itself is removed on landing.
                    affected.Add(target);
                }

                ExpandChainedBonuses(affected, comboPieces);
            }
            else if ((firstKind == Match3BonusKind.Plane &&
                      (IsRocket(secondKind) ||
                       secondKind == Match3BonusKind.Bomb)) ||
                     (secondKind == Match3BonusKind.Plane &&
                      (IsRocket(firstKind) ||
                       firstKind == Match3BonusKind.Bomb)))
            {
                Match3BonusKind carriedKind =
                    firstKind == Match3BonusKind.Plane
                        ? secondKind
                        : firstKind;

                AddPlaneTakeoff(centerColumn, centerRow, affected);

                Match3Piece target = FindPlaneTarget(
                    centerColumn, centerRow);

                if (target != null)
                {
                    affected.Add(target);
                    AddPowerUpEffectAt(
                        carriedKind,
                        target.Column,
                        target.Row,
                        affected);
                }

                ExpandChainedBonuses(affected, comboPieces);
            }
            else
            {
                AddRawBonusEffect(first, -1, affected);
                AddRawBonusEffect(second, -1, affected);
                ExpandChainedBonuses(affected, comboPieces);
            }

            ClearMatches(affected);
            yield return new WaitForSeconds(clearDelay);
            yield return CollapseColumns();
            yield return RefillBoard();
            yield return ResolveBoard(FindAllMatches());
        }

        private Sprite GetBonusSprite(Match3BonusKind kind)
        {
            return kind switch
            {
                Match3BonusKind.RocketHorizontal => rocketHorizontalBonusSprite,
                Match3BonusKind.RocketVertical => rocketVerticalBonusSprite,
                Match3BonusKind.Plane => planeBonusSprite,
                Match3BonusKind.Bomb => bombBonusSprite,
                Match3BonusKind.ColorClear => colorClearBonusSprite,
                _ => null
            };
        }

        private static bool IsRocket(Match3BonusKind kind)
        {
            return kind == Match3BonusKind.RocketHorizontal ||
                   kind == Match3BonusKind.RocketVertical;
        }

        private HashSet<Match3Piece> FindPlaneSquare(
            Match3Piece first, Match3Piece second)
        {
            foreach (Match3Piece candidate in new[] { first, second })
            {
                if (candidate == null || candidate.IsBonus)
                    continue;

                for (int dx = -1; dx <= 0; dx++)
                {
                    for (int dy = -1; dy <= 0; dy++)
                    {
                        int startColumn = candidate.Column + dx;
                        int startRow = candidate.Row + dy;

                        if (!IsInside(startColumn, startRow) ||
                            !IsInside(startColumn + 1, startRow + 1))
                            continue;

                        Match3Piece a = pieces[startColumn, startRow];
                        Match3Piece b = pieces[startColumn + 1, startRow];
                        Match3Piece d = pieces[startColumn, startRow + 1];
                        Match3Piece e = pieces[startColumn + 1, startRow + 1];

                        if (a == null || b == null || d == null || e == null)
                            continue;

                        if (a.IsBonus || b.IsBonus || d.IsBonus || e.IsBonus)
                            continue;

                        if (a.Type == candidate.Type &&
                            b.Type == candidate.Type &&
                            d.Type == candidate.Type &&
                            e.Type == candidate.Type)
                        {
                            return new HashSet<Match3Piece> { a, b, d, e };
                        }
                    }
                }
            }

            return null;
        }

        private Match3Piece FindFiveLineHost(
            Match3Piece first, Match3Piece second)
        {
            foreach (Match3Piece candidate in new[] { first, second })
            {
                if (candidate == null || candidate.IsBonus)
                    continue;

                if (CountLine(candidate, 1, 0) >= 5 ||
                    CountLine(candidate, 0, 1) >= 5)
                    return candidate;
            }

            return null;
        }

        private Match3Piece FindBombHost(
            Match3Piece first, Match3Piece second)
        {
            foreach (Match3Piece candidate in new[] { first, second })
            {
                if (candidate == null || candidate.IsBonus)
                    continue;

                int horizontal = CountLine(candidate, 1, 0);
                int vertical = CountLine(candidate, 0, 1);

                if (horizontal >= 3 &&
                    vertical >= 3 &&
                    horizontal + vertical - 1 >= 5)
                    return candidate;
            }

            return null;
        }

        private Match3Piece FindRocketHost(
            Match3Piece first,
            Match3Piece second,
            out Match3BonusKind kind)
        {
            kind = Match3BonusKind.None;

            foreach (Match3Piece candidate in new[] { first, second })
            {
                if (candidate == null || candidate.IsBonus)
                    continue;

                int horizontal = CountLine(candidate, 1, 0);
                int vertical = CountLine(candidate, 0, 1);

                if (horizontal == 4)
                {
                    kind = Match3BonusKind.RocketHorizontal;
                    return candidate;
                }

                if (vertical == 4)
                {
                    kind = Match3BonusKind.RocketVertical;
                    return candidate;
                }
            }

            return null;
        }

        private int CountLine(Match3Piece center, int dx, int dy)
        {
            int count = 1;
            count += CountDirection(center, dx, dy);
            count += CountDirection(center, -dx, -dy);
            return count;
        }

        private int CountDirection(Match3Piece center, int dx, int dy)
        {
            int count = 0;
            int column = center.Column + dx;
            int row = center.Row + dy;

            while (IsInside(column, row))
            {
                Match3Piece piece = pieces[column, row];

                if (piece == null ||
                    piece.IsBonus ||
                    piece.Type != center.Type)
                    break;

                count++;
                column += dx;
                row += dy;
            }

            return count;
        }

        private void AddBonusEffect(
            Match3Piece bonus,
            int swappedType,
            HashSet<Match3Piece> affected)
        {
            AddRawBonusEffect(bonus, swappedType, affected);
            ExpandChainedBonuses(affected);
        }

        private void AddRawBonusEffect(
            Match3Piece bonus,
            int swappedType,
            HashSet<Match3Piece> affected)
        {
            if (bonus == null)
                return;

            affected.Add(bonus);

            switch (bonus.BonusKind)
            {
                case Match3BonusKind.RocketHorizontal:
                    AddRow(bonus.Row, affected);
                    break;

                case Match3BonusKind.RocketVertical:
                    AddColumn(bonus.Column, affected);
                    break;

                case Match3BonusKind.Bomb:
                    AddBombArea(
                        bonus.Column,
                        bonus.Row,
                        affected,
                        2);
                    break;

                case Match3BonusKind.Plane:
                    AddPlaneArea(
                        bonus.Column,
                        bonus.Row,
                        affected);
                    break;

                case Match3BonusKind.ColorClear:
                    int typeToClear = swappedType >= 0
                        ? swappedType
                        : FindMostCommonType();
                    AddAllOfType(typeToClear, affected);
                    break;
            }
        }

        private void AddPowerUpEffectAt(
            Match3BonusKind kind,
            int column,
            int row,
            HashSet<Match3Piece> affected)
        {
            if (kind == Match3BonusKind.RocketHorizontal)
                AddRow(row, affected);
            else if (kind == Match3BonusKind.RocketVertical)
                AddColumn(column, affected);
            else if (kind == Match3BonusKind.Bomb)
                AddBombArea(column, row, affected, 2);
            else if (kind == Match3BonusKind.Plane)
                AddPlaneArea(column, row, affected);
        }

        private void AddRow(
            int row,
            HashSet<Match3Piece> affected)
        {
            if (row < 0 || row >= height)
                return;

            for (int column = 0; column < width; column++)
            {
                if (pieces[column, row] != null)
                    affected.Add(pieces[column, row]);
            }
        }

        private void AddColumn(
            int column,
            HashSet<Match3Piece> affected)
        {
            if (column < 0 || column >= width)
                return;

            for (int row = 0; row < height; row++)
            {
                if (pieces[column, row] != null)
                    affected.Add(pieces[column, row]);
            }
        }

        private void AddTripleCross(
            int centerColumn,
            int centerRow,
            HashSet<Match3Piece> affected)
        {
            for (int offset = -1; offset <= 1; offset++)
            {
                AddRow(centerRow + offset, affected);
                AddColumn(centerColumn + offset, affected);
            }
        }

        private void AddBombArea(
            int centerColumn,
            int centerRow,
            HashSet<Match3Piece> affected,
            int radius)
        {
            for (int column = centerColumn - radius;
                 column <= centerColumn + radius;
                 column++)
            {
                for (int row = centerRow - radius;
                     row <= centerRow + radius;
                     row++)
                {
                    if (IsInside(column, row) &&
                        pieces[column, row] != null)
                        affected.Add(pieces[column, row]);
                }
            }
        }

        private void AddPlaneTakeoff(
            int centerColumn,
            int centerRow,
            HashSet<Match3Piece> affected)
        {
            int[,] offsets =
            {
                { 0, 0 },
                { 1, 0 },
                { -1, 0 },
                { 0, 1 },
                { 0, -1 }
            };

            for (int i = 0; i < offsets.GetLength(0); i++)
            {
                int column = centerColumn + offsets[i, 0];
                int row = centerRow + offsets[i, 1];

                if (IsInside(column, row) &&
                    pieces[column, row] != null)
                    affected.Add(pieces[column, row]);
            }
        }

        private void AddPlaneArea(
            int centerColumn,
            int centerRow,
            HashSet<Match3Piece> affected)
        {
            AddPlaneTakeoff(centerColumn, centerRow, affected);

            Match3Piece target =
                FindPlaneTarget(centerColumn, centerRow);

            if (target != null)
                affected.Add(target);
        }

        private Match3Piece FindPlaneTarget(
            int excludedColumn,
            int excludedRow)
        {
            List<Match3Piece> targets =
                FindPlaneTargets(
                    1,
                    excludedColumn,
                    excludedRow);

            return targets.Count > 0
                ? targets[0]
                : null;
        }

        private List<Match3Piece> FindPlaneTargets(
            int count,
            int excludedColumn,
            int excludedRow)
        {
            List<Match3Piece> result = new List<Match3Piece>();
            HashSet<Match3Piece> used = new HashSet<Match3Piece>();

            // First priority: current level goal pieces.
            for (int pass = 0; pass < 2 && result.Count < count; pass++)
            {
                for (int row = 0;
                     row < height && result.Count < count;
                     row++)
                {
                    for (int column = 0;
                         column < width && result.Count < count;
                         column++)
                    {
                        Match3Piece piece = pieces[column, row];

                        if (piece == null ||
                            piece.IsBonus ||
                            (column == excludedColumn &&
                             row == excludedRow) ||
                            used.Contains(piece))
                            continue;

                        bool goalPiece =
                            !piece.IsBonus &&
                            piece.Type == targetType;

                        if ((pass == 0 && !goalPiece) ||
                            (pass == 1 && goalPiece))
                            continue;

                        used.Add(piece);
                        result.Add(piece);
                    }
                }
            }

            return result;
        }

        private int FindMostCommonType()
        {
            int[] counts = new int[palette.Length];

            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    Match3Piece piece = pieces[column, row];

                    if (piece != null &&
                        !piece.IsBonus &&
                        piece.Type >= 0 &&
                        piece.Type < counts.Length)
                        counts[piece.Type]++;
                }
            }

            int bestType = 0;

            for (int i = 1; i < counts.Length; i++)
            {
                if (counts[i] > counts[bestType])
                    bestType = i;
            }

            return bestType;
        }

        private List<Match3Piece> TransformPiecesOfTypeToBonus(
            int type,
            Match3BonusKind kind)
        {
            List<Match3Piece> transformed =
                new List<Match3Piece>();

            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    Match3Piece piece = pieces[column, row];

                    if (piece == null ||
                        piece.IsBonus ||
                        piece.Type != type)
                        continue;

                    Match3BonusKind actualKind = kind;

                    if (IsRocket(kind))
                    {
                        actualKind =
                            (column + row) % 2 == 0
                                ? Match3BonusKind.RocketHorizontal
                                : Match3BonusKind.RocketVertical;
                    }

                    piece.SetBonus(
                        actualKind,
                        GetBonusSprite(actualKind),
                        cellSize * 0.90f);

                    transformed.Add(piece);
                }
            }

            return transformed;
        }

        private void AddAllOfType(
            int type,
            HashSet<Match3Piece> affected)
        {
            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    Match3Piece piece = pieces[column, row];

                    if (piece != null &&
                        !piece.IsBonus &&
                        piece.Type == type)
                        affected.Add(piece);
                }
            }
        }

        private void AddAllPieces(
            HashSet<Match3Piece> affected)
        {
            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    if (pieces[column, row] != null)
                        affected.Add(pieces[column, row]);
                }
            }
        }

        private void ExpandChainedBonuses(
            HashSet<Match3Piece> affected,
            HashSet<Match3Piece> ignored = null)
        {
            Queue<Match3Piece> queue = new Queue<Match3Piece>();
            HashSet<Match3Piece> expanded =
                new HashSet<Match3Piece>();

            foreach (Match3Piece piece in affected)
            {
                if (piece != null &&
                    piece.IsBonus &&
                    (ignored == null || !ignored.Contains(piece)))
                    queue.Enqueue(piece);
            }

            while (queue.Count > 0)
            {
                Match3Piece bonus = queue.Dequeue();

                if (bonus == null ||
                    expanded.Contains(bonus) ||
                    (ignored != null && ignored.Contains(bonus)))
                    continue;

                expanded.Add(bonus);

                HashSet<Match3Piece> extra =
                    new HashSet<Match3Piece> { bonus };

                AddRawBonusEffect(bonus, -1, extra);

                foreach (Match3Piece piece in extra)
                {
                    if (piece == null)
                        continue;

                    bool wasNew = affected.Add(piece);

                    if (wasNew &&
                        piece.IsBonus &&
                        (ignored == null ||
                         !ignored.Contains(piece)))
                        queue.Enqueue(piece);
                }
            }
        }

        private void CheckEndConditions()
        {
            if (collectedTarget >= targetCount)
            {
                levelWon = true;
                gameEnded = true;
                return;
            }

            if (moves >= maxMoves)
            {
                levelWon = false;
                gameEnded = true;
            }
        }

        private IEnumerator FinishLevelFlow()
        {
            inputLocked = true;

            if (levelWon)
            {
                GameSettingsManager.PlayWin();
                yield return new WaitForSeconds(1.8f);
                CaseSession.CompleteCurrentSearch();
                SceneManager.LoadScene("SampleScene");
            }
            else
            {
                GameSettingsManager.PlayLose();
                yield return new WaitForSeconds(2.0f);
                SceneManager.LoadScene("Match3");
            }
        }

        private IEnumerator CollapseColumns()
        {
            bool movedAny = false;

            for (int column = 0; column < width; column++)
            {
                int targetRow = 0;

                for (int row = 0; row < height; row++)
                {
                    Match3Piece piece = pieces[column, row];
                    if (piece == null)
                        continue;

                    if (row != targetRow)
                    {
                        pieces[column, targetRow] = piece;
                        pieces[column, row] = null;

                        piece.SetCoordinates(column, targetRow);
                        StartCoroutine(piece.MoveTo(WorldPosition(column, targetRow), fallDuration));
                        movedAny = true;
                    }

                    targetRow++;
                }
            }

            if (movedAny)
                yield return new WaitForSeconds(fallDuration);
        }

        private IEnumerator RefillBoard()
        {
            bool createdAny = false;

            for (int column = 0; column < width; column++)
            {
                int missing = 0;

                for (int row = 0; row < height; row++)
                {
                    if (pieces[column, row] != null)
                        continue;

                    int type = Random.Range(0, palette.Length);
                    Vector3 target = WorldPosition(column, row);
                    Vector3 spawn = target + Vector3.up * cellSize * (height + missing + 1);

                    Match3Piece piece = CreatePiece(type, column, row, spawn);
                    pieces[column, row] = piece;

                    StartCoroutine(piece.MoveTo(target, fallDuration));
                    missing++;
                    createdAny = true;
                }
            }

            if (createdAny)
                yield return new WaitForSeconds(fallDuration);
        }

        private HashSet<Match3Piece> FindAllMatches()
        {
            HashSet<Match3Piece> result = new HashSet<Match3Piece>();

            for (int row = 0; row < height; row++)
            {
                int runStart = 0;

                while (runStart < width)
                {
                    Match3Piece startPiece = pieces[runStart, row];
                    if (startPiece == null || startPiece.IsBonus)
                    {
                        runStart++;
                        continue;
                    }

                    int runEnd = runStart + 1;
                    while (runEnd < width &&
                           pieces[runEnd, row] != null &&
                           !pieces[runEnd, row].IsBonus &&
                           pieces[runEnd, row].Type == startPiece.Type)
                    {
                        runEnd++;
                    }

                    if (runEnd - runStart >= 3)
                    {
                        for (int column = runStart; column < runEnd; column++)
                            result.Add(pieces[column, row]);
                    }

                    runStart = runEnd;
                }
            }

            for (int column = 0; column < width; column++)
            {
                int runStart = 0;

                while (runStart < height)
                {
                    Match3Piece startPiece = pieces[column, runStart];
                    if (startPiece == null || startPiece.IsBonus)
                    {
                        runStart++;
                        continue;
                    }

                    int runEnd = runStart + 1;
                    while (runEnd < height &&
                           pieces[column, runEnd] != null &&
                           !pieces[column, runEnd].IsBonus &&
                           pieces[column, runEnd].Type == startPiece.Type)
                    {
                        runEnd++;
                    }

                    if (runEnd - runStart >= 3)
                    {
                        for (int row = runStart; row < runEnd; row++)
                            result.Add(pieces[column, row]);
                    }

                    runStart = runEnd;
                }
            }

            return result;
        }

        private void CreateBoardWithoutStartingMatches()
        {
            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    int type = ChooseTypeWithoutImmediateMatch(column, row);
                    Match3Piece piece = CreatePiece(type, column, row, WorldPosition(column, row));
                    pieces[column, row] = piece;
                }
            }
        }

        private int ChooseTypeWithoutImmediateMatch(int column, int row)
        {
            List<int> candidates = new List<int>();

            for (int type = 0; type < palette.Length; type++)
            {
                bool horizontalMatch =
                    column >= 2 &&
                    pieces[column - 1, row] != null &&
                    pieces[column - 2, row] != null &&
                    pieces[column - 1, row].Type == type &&
                    pieces[column - 2, row].Type == type;

                bool verticalMatch =
                    row >= 2 &&
                    pieces[column, row - 1] != null &&
                    pieces[column, row - 2] != null &&
                    pieces[column, row - 1].Type == type &&
                    pieces[column, row - 2].Type == type;

                if (!horizontalMatch && !verticalMatch)
                    candidates.Add(type);
            }

            return candidates[Random.Range(0, candidates.Count)];
        }

        private Match3Piece CreatePiece(int type, int column, int row, Vector3 position)
        {
            GameObject pieceObject = new GameObject($"Piece_{column}_{row}");
            pieceObject.transform.SetParent(transform);
            pieceObject.transform.position = position;

            Match3Piece piece = pieceObject.AddComponent<Match3Piece>();
            piece.Initialize(type, column, row, pieceSprites[type], Color.white, cellSize * 0.86f);

            return piece;
        }

        private Vector3 WorldPosition(int column, int row)
        {
            return new Vector3(
                StartX + column * cellSize,
                StartY + row * cellSize,
                0f);
        }

        private bool IsInside(int column, int row)
        {
            return column >= 0 && column < width && row >= 0 && row < height;
        }

        private void ConfigureCamera()
        {
            mainCamera = Camera.main;

            if (mainCamera == null)
            {
                GameObject cameraObject = new GameObject("Main Camera");
                cameraObject.tag = "MainCamera";
                mainCamera = cameraObject.AddComponent<Camera>();
                cameraObject.AddComponent<AudioListener>();
            }

            mainCamera.orthographic = true;
            mainCamera.transform.position = new Vector3(0f, 0f, -10f);
            mainCamera.orthographicSize = height * cellSize * 0.66f;
            mainCamera.backgroundColor = new Color(0.035f, 0.055f, 0.085f);
        }

        private void OnGUI()
        {
            if (hudCardTexture == null || pieceTextures == null)
                return;

            bool settingsBlocked = GameSettingsManager.IsSettingsOpen;
            if (settingsBlocked)
                GUI.enabled = false;

            float scale = MobileLayout.Scale;
            Rect safe = MobileLayout.SafeAreaGui;

            GUIStyle titleStyle = CreateLabelStyle(17, FontStyle.Normal, TextAnchor.UpperCenter, scale);
            titleStyle.normal.textColor = new Color(0.75f, 0.80f, 0.88f);

            GUIStyle valueStyle = CreateLabelStyle(34, FontStyle.Bold, TextAnchor.MiddleCenter, scale);
            GUIStyle goalValueStyle = CreateLabelStyle(26, FontStyle.Bold, TextAnchor.MiddleLeft, scale);
            GUIStyle goalTitleStyle = CreateLabelStyle(15, FontStyle.Normal, TextAnchor.MiddleLeft, scale);
            goalTitleStyle.normal.textColor = new Color(0.75f, 0.80f, 0.88f);

            float cardHeight = 92f * scale;
            float movesWidth = 190f * scale;
            float goalWidth = 330f * scale;
            float scoreWidth = 190f * scale;
            float gap = 16f * scale;
            float totalWidth = movesWidth + goalWidth + scoreWidth + gap * 2f;
            float startX = safe.x + (safe.width - totalWidth) * 0.5f;
            float y = safe.y + 22f * scale;

            Rect movesRect = new Rect(startX, y, movesWidth, cardHeight);
            Rect goalRect = new Rect(startX + movesWidth + gap, y, goalWidth, cardHeight);
            Rect scoreRect = new Rect(startX + movesWidth + gap + goalWidth + gap, y, scoreWidth, cardHeight);

            DrawCard(movesRect, hudCardTexture);
            DrawCard(goalRect, hudCardStrongTexture);
            DrawCard(scoreRect, hudCardTexture);

            GUI.Label(new Rect(movesRect.x, movesRect.y + 7f * scale, movesRect.width, 22f * scale), "ХОДЫ", titleStyle);
            GUI.Label(new Rect(movesRect.x, movesRect.y + 26f * scale, movesRect.width, 55f * scale), MovesLeft.ToString(), valueStyle);

            float iconSize = 58f * scale;
            Rect iconRect = new Rect(goalRect.x + 18f * scale, goalRect.y + 17f * scale, iconSize, iconSize);
            GUI.DrawTexture(iconRect, pieceTextures[targetType], ScaleMode.ScaleToFit, true);

            GUI.Label(
                new Rect(goalRect.x + 88f * scale, goalRect.y + 16f * scale, goalRect.width - 102f * scale, 25f * scale),
                $"ЦЕЛЬ · {pieceNames[targetType]}",
                goalTitleStyle);

            GUI.Label(
                new Rect(goalRect.x + 88f * scale, goalRect.y + 36f * scale, goalRect.width - 102f * scale, 42f * scale),
                $"{Mathf.Min(collectedTarget, targetCount)} / {targetCount}",
                goalValueStyle);

            GUI.Label(new Rect(scoreRect.x, scoreRect.y + 7f * scale, scoreRect.width, 22f * scale), "СЧЁТ", titleStyle);
            GUI.Label(new Rect(scoreRect.x, scoreRect.y + 26f * scale, scoreRect.width, 55f * scale), score.ToString(), valueStyle);

            if (gameEnded)
                DrawResultOverlay(scale);
            else
                DrawInventory(scale);

            if (settingsBlocked)
                GUI.enabled = true;
        }

        private static float InventoryScale()
        {
            return MobileLayout.Scale;
        }

        private Rect InventoryRect(float scale)
        {
            Rect safe = MobileLayout.SafeAreaGui;
            return new Rect(
                safe.xMax - 266f * scale - 18f * scale,
                safe.y + 150f * scale,
                266f * scale,
                368f * scale);
        }

        private bool IsPointerOverInventory(Vector2 screenPosition)
        {
            float scale = InventoryScale();
            Rect rect = InventoryRect(scale);
            Vector2 uiPoint = MobileLayout.ScreenToGui(screenPosition);
            return rect.Contains(uiPoint);
        }

        private void DrawInventory(float scale)
        {
            Rect bounds = InventoryRect(scale);
            DrawCard(bounds, hudCardStrongTexture);

            GUIStyle heading = CreateLabelStyle(
                20, FontStyle.Bold, TextAnchor.MiddleCenter, scale);
            GUIStyle helper = CreateLabelStyle(
                14, FontStyle.Normal, TextAnchor.MiddleCenter, scale);

            helper.wordWrap = true;
            helper.normal.textColor = new Color(0.82f, 0.86f, 0.94f);

            GUI.Label(new Rect(bounds.x, bounds.y + 11f * scale,
                bounds.width, 29f * scale),
                "БОНУСЫ", heading);

            GUIStyle button = new GUIStyle(GUI.skin.button)
            {
                fontSize = Mathf.RoundToInt(15f * scale),
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true
            };

            string[] ids = { "Moves5", "Bomb", "Plane", "ColorClear" };
            string[] names = { "+5 ХОДОВ", "БОМБА", "САМОЛЁТИК", "ЦВЕТ" };

            for (int i = 0; i < ids.Length; i++)
            {
                string boosterId = ids[i];
                int count = BureauEconomy.BoosterCount(boosterId);
                GUI.enabled = count > 0 && !inputLocked && !gameEnded;

                string prefix = selectedInventoryBooster == boosterId ? "✓ " : "";
                string label = prefix + names[i] + $" · {count}";

                if (GUI.Button(new Rect(bounds.x + 12f * scale,
                    bounds.y + (48f + i * 63f) * scale,
                    bounds.width - 24f * scale, 55f * scale),
                    label, button))
                {
                    if (boosterId == "Moves5")
                    {
                        if (BureauEconomy.TryUseBooster(boosterId))
                        {
                            maxMoves += 5;
                            selectedInventoryBooster = null;
                        }
                    }
                    else
                    {
                        selectedInventoryBooster =
                            selectedInventoryBooster == boosterId
                                ? null : boosterId;
                    }
                }

                GUI.enabled = true;
            }

            GUI.Label(new Rect(bounds.x + 12f * scale,
                bounds.y + 306f * scale,
                bounds.width - 24f * scale,
                54f * scale),
                string.IsNullOrEmpty(selectedInventoryBooster)
                    ? "Купите бонусы в разделе «Развитие»."
                    : "Нажмите на обычную фишку, чтобы поставить бонус.",
                helper);
        }

        private GUIStyle CreateLabelStyle(int fontSize, FontStyle fontStyle, TextAnchor alignment, float scale)
        {
            GUIStyle style = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.RoundToInt(fontSize * scale),
                fontStyle = fontStyle,
                alignment = alignment
            };

            style.normal.textColor = Color.white;
            return style;
        }

        private void DrawCard(Rect rect, Texture2D texture)
        {
            GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true);
        }

        private void DrawResultOverlay(float scale)
        {
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), overlayTexture, ScaleMode.StretchToFill);

            float width = 600f * scale;
            float height = 250f * scale;
            Rect safe = MobileLayout.SafeAreaGui;
            Rect card = new Rect(
                safe.center.x - width * 0.5f,
                safe.center.y - height * 0.5f,
                width,
                height);

            DrawCard(card, resultCardTexture);

            GUIStyle badgeStyle = CreateLabelStyle(17, FontStyle.Bold, TextAnchor.MiddleCenter, scale);
            badgeStyle.normal.textColor = levelWon
                ? new Color(0.55f, 0.94f, 0.68f)
                : new Color(1f, 0.66f, 0.55f);

            GUIStyle headingStyle = CreateLabelStyle(34, FontStyle.Bold, TextAnchor.MiddleCenter, scale);
            GUIStyle bodyStyle = CreateLabelStyle(19, FontStyle.Normal, TextAnchor.MiddleCenter, scale);
            bodyStyle.normal.textColor = new Color(0.78f, 0.82f, 0.88f);

            string badge = levelWon ? "ДЕЛО ПРОДВИНУЛОСЬ" : "ПОПРОБУЕМ ЕЩЁ РАЗ";
            string heading = levelWon ? "Улика получена" : "Ходы закончились";
            string body = levelWon
                ? "Новая улика добавлена в дело. Возвращаемся в бюро..."
                : "Нужно собрать цель до окончания ходов. Уровень начнётся заново.";

            GUI.Label(new Rect(card.x, card.y + 30f * scale, card.width, 28f * scale), badge, badgeStyle);
            GUI.Label(new Rect(card.x + 20f * scale, card.y + 72f * scale, card.width - 40f * scale, 55f * scale), heading, headingStyle);
            GUI.Label(new Rect(card.x + 36f * scale, card.y + 142f * scale, card.width - 72f * scale, 54f * scale), body, bodyStyle);
        }
    }
}
