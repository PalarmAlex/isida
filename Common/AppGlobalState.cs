using ISIDA.Actions;
using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Psychic.Automatism;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

/// <summary>
/// Глобальные переменные с thread-safe доступом через ReaderWriterLockSlim
/// </summary>
public static class AppGlobalState
{
  // Глобальная блокировка для синхронизации доступа ко всем свойствам
  private static readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();

  #region Автоматизмы

  private static int _currentActiveAutomatizmId = 0;
  private static int _lastAutomatizmPulse = 0;
  private static int _automatizmNodeId = 0;
  private static int _currentFindAtmzStepCount = 0;
  private static int _lastRunAutomatizmPulsCount = 0;
  private static int _lastTriggerStimulusID = 0;
  private static bool _isAutomatizmChainActive = false;

  #endregion

  #region Рефлексы

  private static int _detectedReflexNodeId = 0;
  private static int _lastOrientationReflexType = 0;
  private static int _lastOrientationReflexPulse = 0;
  private static int _lastThinkingLevel = 0;       // 0 = не активирован, 1 = УМ1, 2 = УМ2
  private static bool _lastThinkingLevelSuccess = false;

  /// <summary>Снимок главного цикла мышления (для ResearchLogger / UI).</summary>
  private static int _mainThinkingCycleId = 0;
  private static int _mainThinkingCycleWeight = 0;
  private static int _mainThinkingCycleProblemNodeId = 0;
  private static int _mainThinkingCycleThemeId = 0;
  private static int _mainThinkingCyclePurposeId = 0;
  private static string _mainThinkingCycleLastStrategyId = null;
  private static bool _mainThinkingCycleAwaitingEvaluation = false;
  private static int _mainThinkingCyclePendingSolutionAutomatizmId = 0;

  /// <summary>Фоновые циклы мышления (снимок после шага диспетчера), упорядочены по убыванию веса.</summary>
  private static PublishedBackgroundThinkingCycleSnapshot[] _publishedBackgroundThinkingCycles =
      Array.Empty<PublishedBackgroundThinkingCycleSnapshot>();

  private static bool _flgConditionReflexes = false;
  private static bool _isReflexChainActive = false;
  private static List<int> _geneticReflexesActions = new List<int>();
  private static List<int> _conditionReflexesActions = new List<int>();
  private static int _lastDetectedReflexNodeId = 0; // Для валидации изменений
  private static int _currentGeneticReflexID = 0; // ID безусловного рефлекса, чьи действия в GeneticReflexesActions
  /// <summary>ID условного рефлекса, активировавшего моторный ответ (для адаптера среды до снимка в UI).</summary>
  private static int _currentConditionedReflexID = 0;

  /// <summary>CS₁ эпизода активации через сенсорный гейт (0 — активация не через гейт).</summary>
  private static int _currentReflexEpisodeGateCs1 = 0;

  /// <summary>CS₂ эпизода активации через сенсорный гейт (0 — активация не через гейт).</summary>
  private static int _currentReflexEpisodeGateCs2 = 0;

  #endregion

  #region Состояние симбионта

  private static HomeostasisState _currentOverallState = HomeostasisState.Normal;
  private static int _dominantParam = 0;
  private static bool _isDead = false;
  private static bool _isSleeping = false;
  private static bool _isNewConditions = false;
  private static List<GomeostasSystem.BehaviorStyle> _activeStyles = new List<GomeostasSystem.BehaviorStyle>();
  private static List<AdaptiveActionsSystem.AdaptiveAction> _activeAdaptiveActions = new List<AdaptiveActionsSystem.AdaptiveAction>();

  #endregion

  #region Эволюция и время жизни

  private static int _defaultAdaptiveActionIdage = 0;
  private static int _evolutionStage = 0;
  private static int _lifetime = 0;

  #endregion

  #region Пульт — режим наблюдения

  private static bool _observationMode = false;
  private static bool _teachingMode = false;
  private static bool _teachingSwitch = false;
  private static bool _assessmentAppliedThisPulse = false;
  private static bool _hostEnvironmentDegraded = false;
  private static bool _homeostasisPulseSpeedDriftEnabled = true;

  #endregion

  #region Оценка оператора

  private static int _waitingPeriodCountdown = 0;
  private static bool _waitingForOperatorEvaluation = false;
  /// <summary>ID автоматизма, запущенного перед окном ожидания (для отложенной оценки, если поля психики обнулились).</summary>
  private static int _automatizmIdWaitingForOperatorEvaluation = 0;
  private static int _lastAutomatizmEvaluationTime = 0;
  private static int _waitingPeriodForActionsVal = 0;
  private static int _noOperatorStimulusSilencePulses = 30;
  private static HomeostasisState _stateBeforeOperatorImpact = HomeostasisState.Normal;

  /// <summary>Снимок значений параметров гомеостаза на момент старта отслеживания автоматизма (до ответа оператора).</summary>
  private static Dictionary<int, float> _operatorEvalParameterValuesBefore;

  /// <summary>ID параметра, выбранного как фокус оценки (доминант на момент старта отслеживания).</summary>
  private static int _operatorEvalFocusParameterId;

  /// <summary>Есть ли валидный снимок для оценки по дельте параметров.</summary>
  private static bool _operatorEvalParameterSnapshotValid;

  /// <summary>
  /// До применения конфига движком период ожидания в пульсах может быть 0 — тогда окно ответа считалось закрытым,
  /// TryScheduleDeferredOperatorEvaluationOnStimulus сбрасывал зеркало и сдвиги не создавались. Дефолт 30 пульсов, как у IsidaEngine.
  /// </summary>
  private static int GetEffectiveWaitingPeriodForActionsVal()
  {
    return _waitingPeriodForActionsVal > 0 ? _waitingPeriodForActionsVal : 30;
  }

  #endregion

  #region Вербальные образы

  private static int _curActiveVerbalId = 0;
  private static int _curActiveCommandId = 0;

  #endregion

  #region Промпт свойств симбионта

  /// <summary>
  /// Базовая часть промпта (общая для всех генераций) — параметры симбионта без текстов вставки.
  /// Обновляется движком через GomeostasSystem.UpdateAgentPropertiesPromptContent().
  /// </summary>
  private static string _agentPropertiesPromptContent = string.Empty;

  /// <summary>
  /// Текстовая строка промпта для генерации
  /// </summary>
  public static string AgentPropertiesPromptContent
  {
    get
    {
      _lock.EnterReadLock();
      try { return _agentPropertiesPromptContent ?? string.Empty; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _agentPropertiesPromptContent = value ?? string.Empty; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  #endregion

  #region Эпизодическая память

  /// <summary>Образ стимула (действий оператора) перед ответом Beast</summary>
  private static int _curStimulusImageId = 0;

  /// <summary>Текущая значимость стимула (−10…10) после последнего применения воздействий с пульта; для учительского правила в эпизодике.</summary>
  private static int _currentStimulsEffect = 0;

  /// <summary>Предыдущая значимость стимула до последнего сдвига при воздействии с пульта; для прямого правила в эпизодике.</summary>
  private static int _prevStimulsEffect = 0;

  /// <summary>Образ стимула (действий оператора) перед ответом Beast</summary>
  public static int CurStimulusImageId
  {
    get { _lock.EnterReadLock(); try { return _curStimulusImageId; } finally { _lock.ExitReadLock(); } }
    set { _lock.EnterWriteLock(); try { _curStimulusImageId = value; } finally { _lock.ExitWriteLock(); } }
  }

  /// <summary>Текущая значимость стимула (−10…10) после последнего применения воздействий с пульта.</summary>
  public static int CurrentStimulsEffect
  {
    get { _lock.EnterReadLock(); try { return _currentStimulsEffect; } finally { _lock.ExitReadLock(); } }
    set { _lock.EnterWriteLock(); try { _currentStimulsEffect = value; } finally { _lock.ExitWriteLock(); } }
  }

  /// <summary>Предыдущая значимость стимула (значение «текущей» до последнего сдвига при воздействии с пультом).</summary>
  public static int PrevStimulsEffect
  {
    get { _lock.EnterReadLock(); try { return _prevStimulsEffect; } finally { _lock.ExitReadLock(); } }
    set { _lock.EnterWriteLock(); try { _prevStimulsEffect = value; } finally { _lock.ExitWriteLock(); } }
  }

  /// <summary>
  /// Атомарно сдвигает пару значимости стимула: предыдущая ← бывшая текущая, текущая ← новое значение (уже с учётом обнуления для стимула без гомео-кнопок и усечения −10…10).
  /// </summary>
  /// <param name="newCurrentStimulsEffect">Новое значение текущей значимости.</param>
  public static void AdvanceStimulusEffectPair(int newCurrentStimulsEffect)
  {
    _lock.EnterWriteLock();
    try
    {
      _prevStimulsEffect = _currentStimulsEffect;
      _currentStimulsEffect = newCurrentStimulsEffect;
    }
    finally
    {
      _lock.ExitWriteLock();
    }
  }

  #endregion

  #region Автоматизмы - Свойства и методы

  /// <summary>
  /// ID триггера с пульта
  /// </summary>
  public static int LastTriggerStimulusID
  {
    get
    {
      _lock.EnterReadLock();
      try { return _lastTriggerStimulusID; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _lastTriggerStimulusID = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Флаг активности цепочки автоматизмов (thread-safe)
  /// </summary>
  public static bool IsAutomatizmChainActive
  {
    get
    {
      _lock.EnterReadLock();
      try { return _isAutomatizmChainActive; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _isAutomatizmChainActive = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// ID текущего активного автоматизма (thread-safe)
  /// </summary>
  public static int CurrentActiveAutomatizmId
  {
    get
    {
      _lock.EnterReadLock();
      try { return _currentActiveAutomatizmId; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _currentActiveAutomatizmId = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Пульс, на котором был активирован последний автоматизм (thread-safe)
  /// </summary>
  public static int LastAutomatizmPulse
  {
    get
    {
      _lock.EnterReadLock();
      try { return _lastAutomatizmPulse; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _lastAutomatizmPulse = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Последний распознанный узел дерева автоматизмов (thread-safe)
  /// </summary>
  public static int AutomatizmNodeId
  {
    get
    {
      _lock.EnterReadLock();
      try { return _automatizmNodeId; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _automatizmNodeId = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Текущий шаг при поиске автоматизма в узлах ветки дерева автоматизмов (thread-safe)
  /// </summary>
  public static int CurrentFindAtmzStepCount
  {
    get
    {
      _lock.EnterReadLock();
      try { return _currentFindAtmzStepCount; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _currentFindAtmzStepCount = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Пульс, на котором был запущен текущий автоматизм (thread-safe)
  /// </summary>
  public static int LastRunAutomatizmPulsCount
  {
    get
    {
      _lock.EnterReadLock();
      try { return _lastRunAutomatizmPulsCount; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _lastRunAutomatizmPulsCount = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Обновить информацию об активации автоматизма
  /// </summary>
  public static void UpdateAutomatizmInfo(int automatizmId, int pulse)
  {
    CurrentActiveAutomatizmId = automatizmId;
    LastAutomatizmPulse = pulse;
  }

  /// <summary>
  /// Сбросить информацию об автоматизме
  /// </summary>
  public static void ResetAutomatizmInfo()
  {
    CurrentActiveAutomatizmId = 0;
    LastAutomatizmPulse = 0;
  }

  /// <summary>
  /// Получить информацию об активации автоматизма
  /// </summary>
  public static (int Id, int Pulse) GetAutomatizmInfo()
  {
    return (CurrentActiveAutomatizmId, LastAutomatizmPulse);
  }

  #endregion

  #region Рефлексы - Свойства и методы

  /// <summary>
  /// Флаг активности цепочки рефлексов (thread-safe)
  /// </summary>
  public static bool IsReflexChainActive
  {
    get
    {
      _lock.EnterReadLock();
      try { return _isReflexChainActive; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _isReflexChainActive = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Последний распознанный узел дерева рефлексов (thread-safe)
  /// </summary>
  public static int DetectedReflexNodeId
  {
    get
    {
      _lock.EnterReadLock();
      try { return _detectedReflexNodeId; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try
      {
        _lastDetectedReflexNodeId = _detectedReflexNodeId;
        _detectedReflexNodeId = value;
      }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Тип последнего активированного ориентировочного рефлекса (0 = нет, 1 = ОР1, 2 = ОР2)
  /// </summary>
  public static int LastOrientationReflexType
  {
    get => _lastOrientationReflexType;
    internal set => _lastOrientationReflexType = value;
  }

  /// <summary>
  /// Пульс, на котором был активирован последний ориентировочный рефлекс
  /// </summary>
  public static int LastOrientationReflexPulse
  {
    get => _lastOrientationReflexPulse;
    internal set => _lastOrientationReflexPulse = value;
  }

  /// <summary>
  /// Флаг наличия условных рефлексов
  /// </summary>
  public static bool FlgConditionReflexes
  {
    get => _flgConditionReflexes;
    set => _flgConditionReflexes = value;
  }

  /// <summary>
  /// Текущие активные безусловные рефлексы
  /// </summary>
  public static IReadOnlyList<int> GeneticReflexesActions
  {
    get => _geneticReflexesActions;
  }

  /// <summary>
  /// Текущие активные условные рефлексы
  /// </summary>
  public static IReadOnlyList<int> ConditionedReflexesActions
  {
    get => _conditionReflexesActions;
  }

  /// <summary>
  /// Обновить информацию об активации ориентировочного рефлекса
  /// </summary>
  /// <param name="type">Тип рефлекса: 1 = ОР1, 2 = ОР2</param>
  /// <param name="pulse">Пульс активации</param>
  public static void UpdateOrientationReflexInfo(int type, int pulse)
  {
    LastOrientationReflexType = type;
    LastOrientationReflexPulse = pulse;
  }

  /// <summary>
  /// Получить информацию об активации ориентировочного рефлекса
  /// </summary>
  /// <returns>Кортеж (тип, пульс)</returns>
  public static (int Type, int Pulse) GetOrientationReflexInfo()
  {
    return (LastOrientationReflexType, LastOrientationReflexPulse);
  }

  /// <summary>
  /// Сбросить информацию об ориентировочном рефлексе
  /// </summary>
  public static void ResetOrientationReflexInfo()
  {
    LastOrientationReflexType = 0;
    LastOrientationReflexPulse = 0;
  }

  /// <summary>
  /// Обновить информацию об активации уровня мышления (УМ1 или УМ2)
  /// </summary>
  /// <param name="level">Уровень: 1 = УМ1 (штатный автоматизм), 2 = УМ2 (правила эпизодической памяти)</param>
  /// <param name="success">true — проблема решена на этом уровне, false — не решена</param>
  public static void UpdateThinkingLevelInfo(int level, bool success)
  {
    _lastThinkingLevel = level;
    _lastThinkingLevelSuccess = success;
  }

  /// <summary>
  /// Получить информацию об активации уровня мышления
  /// </summary>
  /// <returns>Кортеж (уровень 1/2 или 0, успех)</returns>
  public static (int Level, bool Success) GetThinkingLevelInfo()
  {
    return (_lastThinkingLevel, _lastThinkingLevelSuccess);
  }

  /// <summary>
  /// Сбросить информацию об уровне мышления
  /// </summary>
  public static void ResetThinkingLevelInfo()
  {
    _lastThinkingLevel = 0;
    _lastThinkingLevelSuccess = false;
  }

  /// <summary>Обновить снимок главного цикла мышления (вызывается из PsychicSystem после шага диспетчера).</summary>
  public static void UpdateMainThinkingCycleSnapshot(int cycleId, int weight, int problemNodeId, int themeId, int purposeId, string lastStrategyId,
      bool awaitingEvaluation = false, int pendingSolutionAutomatizmId = 0)
  {
    _mainThinkingCycleId = cycleId;
    _mainThinkingCycleWeight = weight;
    _mainThinkingCycleProblemNodeId = problemNodeId;
    _mainThinkingCycleThemeId = themeId;
    _mainThinkingCyclePurposeId = purposeId;
    _mainThinkingCycleLastStrategyId = lastStrategyId;
    _mainThinkingCycleAwaitingEvaluation = awaitingEvaluation;
    _mainThinkingCyclePendingSolutionAutomatizmId = pendingSolutionAutomatizmId;
  }

  /// <summary>Сбросить снимок главного цикла (нет активного главного цикла).</summary>
  public static void ClearMainThinkingCycleSnapshot()
  {
    _mainThinkingCycleId = 0;
    _mainThinkingCycleWeight = 0;
    _mainThinkingCycleProblemNodeId = 0;
    _mainThinkingCycleThemeId = 0;
    _mainThinkingCyclePurposeId = 0;
    _mainThinkingCycleLastStrategyId = null;
    _mainThinkingCycleAwaitingEvaluation = false;
    _mainThinkingCyclePendingSolutionAutomatizmId = 0;
    _publishedBackgroundThinkingCycles = Array.Empty<PublishedBackgroundThinkingCycleSnapshot>();
  }

  /// <summary>Публикует список фоновых циклов (после обновления главного).</summary>
  /// <param name="cycles">Снимки без главного цикла, обычно уже отсортированы по убыванию веса.</param>
  public static void UpdatePublishedBackgroundThinkingCycles(IReadOnlyList<PublishedBackgroundThinkingCycleSnapshot> cycles)
  {
    if (cycles == null || cycles.Count == 0)
    {
      _publishedBackgroundThinkingCycles = Array.Empty<PublishedBackgroundThinkingCycleSnapshot>();
      return;
    }
    var arr = new PublishedBackgroundThinkingCycleSnapshot[cycles.Count];
    for (int i = 0; i < cycles.Count; i++)
      arr[i] = cycles[i];
    _publishedBackgroundThinkingCycles = arr;
  }

  /// <summary>Копия снимка фоновых циклов для логирования.</summary>
  /// <returns>Массив снимков (может быть пустым).</returns>
  public static PublishedBackgroundThinkingCycleSnapshot[] GetPublishedBackgroundThinkingCycles()
  {
    var a = _publishedBackgroundThinkingCycles;
    if (a == null || a.Length == 0)
      return Array.Empty<PublishedBackgroundThinkingCycleSnapshot>();
    var copy = new PublishedBackgroundThinkingCycleSnapshot[a.Length];
    Array.Copy(a, copy, a.Length);
    return copy;
  }

  /// <summary>Текущий снимок главного цикла мышления для логирования.</summary>
  public static (int CycleId, int Weight, int ProblemNodeId, int ThemeId, int PurposeId, string LastStrategyId, bool AwaitingEvaluation, int PendingSolutionAutomatizmId) GetMainThinkingCycleSnapshot()
  {
    return (_mainThinkingCycleId, _mainThinkingCycleWeight, _mainThinkingCycleProblemNodeId, _mainThinkingCycleThemeId, _mainThinkingCyclePurposeId, _mainThinkingCycleLastStrategyId, _mainThinkingCycleAwaitingEvaluation, _mainThinkingCyclePendingSolutionAutomatizmId);
  }

  /// <summary>
  /// ID безусловного рефлекса, чьи действия сейчас в GeneticReflexesActions (для клонирования цепочек на стадии 2).
  /// </summary>
  public static int CurrentGeneticReflexID
  {
    get
    {
      _lock.EnterReadLock();
      try { return _currentGeneticReflexID; }
      finally { _lock.ExitReadLock(); }
    }
  }

  /// <summary>
  /// ID условного рефлекса, который активировал моторные действия (G_AD) в текущем эпизоде.
  /// Адаптер среды снимает значение при открытии формы и сразу обнуляет.
  /// Также обнуляется при успешной активации безусловного рефлекса.
  /// </summary>
  public static int CurrentConditionedReflexID
  {
    get
    {
      _lock.EnterReadLock();
      try { return _currentConditionedReflexID; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _currentConditionedReflexID = value > 0 ? value : 0; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Фиксирует путь активации текущего эпизода через сенсорный гейт (пара CS₁→CS₂).
  /// Пара обнуляется при прямой (не через гейт) активации, при б/у-ответе и при снятии
  /// эпизода методом <see cref="CaptureAndClearCurrentReflexEpisode"/>.
  /// </summary>
  /// <param name="gateCs1">ID пускового стимула гейта (CS₁).</param>
  /// <param name="gateCs2">ID пускового образа у-рефлекса (CS₂).</param>
  public static void SetCurrentSensoryGate(int gateCs1, int gateCs2)
  {
    _lock.EnterWriteLock();
    try
    {
      bool valid = gateCs1 > 0 && gateCs2 > 0 && gateCs1 != gateCs2;
      _currentReflexEpisodeGateCs1 = valid ? gateCs1 : 0;
      _currentReflexEpisodeGateCs2 = valid ? gateCs2 : 0;
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>Обнуляет путь сенсорного гейта текущего эпизода (прямая активация, б/у-ответ).</summary>
  public static void ClearCurrentSensoryGate()
  {
    _lock.EnterWriteLock();
    try
    {
      _currentReflexEpisodeGateCs1 = 0;
      _currentReflexEpisodeGateCs2 = 0;
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>
  /// Атомарно снимает и обнуляет эпизод активации у-рефлекса: ID у-рефлекса и (при активации
  /// через сенсорный гейт) пару CS₁→CS₂. Возврат — массив <c>int[]</c>, чтобы адаптер среды
  /// читал эпизод простой рефлексией без зависимости от ValueTuple.
  /// </summary>
  /// <returns>Массив <c>{ reflexId, gateCs1, gateCs2 }</c>; отсутствующие значения — 0.</returns>
  public static int[] CaptureAndClearCurrentReflexEpisode()
  {
    _lock.EnterWriteLock();
    try
    {
      int reflexId = _currentConditionedReflexID > 0 ? _currentConditionedReflexID : 0;
      int gateCs1 = _currentReflexEpisodeGateCs1 > 0 ? _currentReflexEpisodeGateCs1 : 0;
      int gateCs2 = _currentReflexEpisodeGateCs2 > 0 ? _currentReflexEpisodeGateCs2 : 0;

      _currentConditionedReflexID = 0;
      _currentReflexEpisodeGateCs1 = 0;
      _currentReflexEpisodeGateCs2 = 0;

      return new int[] { reflexId, gateCs1, gateCs2 };
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>
  /// Обновить текущие активные безусловные рефлексы и ID рефлекса-источника
  /// </summary>
  /// <param name="actIdArr">Список ID действий</param>
  /// <param name="geneticReflexId">ID безусловного рефлекса (0 если не один рефлекс или нет)</param>
  internal static void UpdateGlobalGeneticReflexesActions(List<int> actIdArr, int geneticReflexId = 0)
  {
    _lock.EnterWriteLock();
    try
    {
      _currentGeneticReflexID = geneticReflexId;
      _geneticReflexesActions.Clear();

      if (actIdArr != null)
      {
        foreach (var act in actIdArr)
        {
          if (act != 0)
            _geneticReflexesActions.Add(act);
        }
      }
    }
    finally
    {
      _lock.ExitWriteLock();
    }
  }

  /// <summary>
  /// Обновить текущие активные условные рефлексы
  /// </summary>
  internal static void UpdateGlobalConditionedReflexesActions(List<int> actIdArr)
  {
    _conditionReflexesActions.Clear();

    if (actIdArr != null)
    {
      foreach (var acr in actIdArr)
      {
        if (acr != 0)
          _conditionReflexesActions.Add(acr);
      }
    }
  }

  #endregion

  #region Состояние симбионта - Свойства и методы

  /// <summary>
  /// Флаг изменения контекста условий
  /// </summary>
  public static bool IsNewConditions
  {
    get => _isNewConditions;
    set => _isNewConditions = value;
  }

  /// <summary>
  /// Состояние гомеостаза симбионта
  /// </summary>
  public enum HomeostasisState
  {
    /// <summary>
    /// Плохо
    /// </summary>
    Bad = -1,
    /// <summary>
    /// Норма
    /// </summary>
    Normal = 0,
    /// <summary>
    /// Хорошо
    /// </summary>
    Well = 1
  }

  /// <summary>
  /// Ухудшение интегрального состояния: переход в «Плохо» из любого другого.
  /// Возврат из «Хорошо» в «Норму» — нормализация (устойчивое состояние), а не ухудшение:
  /// штрафовать автоматизм за то, что среда успокоилась, нельзя. Единая точка для всех
  /// контуров оценки полезности (калькулятор, трекер, психика), иначе слои разойдутся.
  /// </summary>
  /// <param name="stateBefore">Состояние до воздействия.</param>
  /// <param name="stateAfter">Состояние после воздействия.</param>
  /// <returns><c>true</c> — состояние ухудшилось.</returns>
  public static bool IsStateWorsening(HomeostasisState stateBefore, HomeostasisState stateAfter)
  {
    return stateAfter == HomeostasisState.Bad && stateBefore != HomeostasisState.Bad;
  }

  /// <summary>
  /// Единственная точка оценки автоматизма (−1 / 0 / +1). Все контуры (калькулятор гомеостаза,
  /// трекер результатов, психика) обязаны спрашивать оценку здесь, иначе слои разойдутся.
  /// <para>Правила:</para>
  /// <list type="bullet">
  /// <item>состояние выросло (Плохо→Норма/Хорошо, Норма→Хорошо) — успех (+1) независимо от параметров;</item>
  /// <item>падение в «Плохо» — неуспех (−1) независимо от параметров;</item>
   /// <item>осталось «Плохо» — решает динамика параметров: лучше → успех (+1), хуже → неуспех (−1), без изменений → нейтрально (0);</item>
  /// <item>осталось «Норма»/«Хорошо» либо «Хорошо»→«Норма» (нормализация) — оценка не меняется (0).</item>
  /// </list>
  /// </summary>
  /// <param name="stateBefore">Интегральное состояние до выполнения автоматизма.</param>
  /// <param name="stateAfter">Интегральное состояние после выполнения автоматизма.</param>
  /// <param name="parameterDelta">Знак изменения значимых параметров: +1 лучше, −1 хуже, 0 нет значимых изменений.</param>
  /// <returns>−1 — полезность уменьшить, 0 — оставить, +1 — увеличить.</returns>
  public static int AssessAutomatizmOutcome(
      HomeostasisState stateBefore,
      HomeostasisState stateAfter,
      int parameterDelta)
  {
    if (stateAfter > stateBefore)
      return 1;
    if (IsStateWorsening(stateBefore, stateAfter))
      return -1;
    if (stateBefore == HomeostasisState.Bad)
      return parameterDelta > 0 ? 1 : (parameterDelta < 0 ? -1 : 0);
    return 0;
  }

  /// <summary>
  /// Текущее интегральное состояние симбионта
  /// </summary>
  public static HomeostasisState CurrentOverallState
  {
    get => _currentOverallState;
    internal set => _currentOverallState = value;
  }

  /// <summary>
  /// ID текущего доминирующего параметра гомеостаза
  /// </summary>
  public static int DominantParam
  {
    get => _dominantParam;
    set => _dominantParam = value;
  }

  /// <summary>
  /// Флаг смерти симбионта
  /// </summary>
  public static bool IsDead
  {
    get => _isDead;
    set => _isDead = value;
  }

  /// <summary>
  /// Флаг сна симбионта
  /// </summary>
  public static bool IsSleeping
  {
    get => _isSleeping;
    set => _isSleeping = value;
  }

  /// <summary>
  /// Текущие активные стили поведения симбионта
  /// </summary>
  public static IReadOnlyList<GomeostasSystem.BehaviorStyle> ActiveStyles
  {
    get => _activeStyles.AsReadOnly();
  }

  /// <summary>
  /// Текущие активные моторные действия симбионта
  /// </summary>
  public static IReadOnlyList<AdaptiveActionsSystem.AdaptiveAction> ActiveAdaptiveActions
  {
    get => _activeAdaptiveActions.AsReadOnly();
  }

  /// <summary>
  /// Внутренний метод для обновления активных стилей
  /// </summary>
  internal static void UpdateActiveStyles(IEnumerable<GomeostasSystem.BehaviorStyle> styles)
  {
    _activeStyles.Clear();

    if (styles != null)
    {
      foreach (var style in styles)
      {
        if (style != null)
          _activeStyles.Add(style);
      }
    }
  }

  /// <summary>
  /// Внутренний метод для обновления активных моторных действий
  /// </summary>
  internal static void UpdateActiveAdaptiveActions(IEnumerable<AdaptiveActionsSystem.AdaptiveAction> actions)
  {
    _activeAdaptiveActions.Clear();

    if (actions != null)
    {
      foreach (var action in actions)
      {
        if (action != null)
          _activeAdaptiveActions.Add(action);
      }
    }
  }

  #endregion

  #region Эволюция и время жизни - Свойства и методы

  /// <summary>
  /// Моторное действие по умолчанию
  /// </summary>
  public static int DefaultAdaptiveActionId
  {
    get => _defaultAdaptiveActionIdage;
    set => _defaultAdaptiveActionIdage = value;
  }

  /// <summary>
  /// Текущая стадия эволюции симбионта
  /// </summary>
  public static int EvolutionStage
  {
    get => _evolutionStage;
    set => _evolutionStage = value;
  }

  /// <summary>
  /// Время жизни симбионта в пульсах
  /// </summary>
  public static int Lifetime
  {
    get => _lifetime;
    set => _lifetime = value;
  }

  #endregion

  #region Пульт — режим наблюдения (свойства)

  /// <summary>
  /// Режим наблюдения: при true воздействия с пульта не меняют параметры гомеостаза симбионта.
  /// Исходящие автоматизмы и рефлексы при этом исполняются (в отличие от <see cref="HostEnvironmentDegraded"/>).
  /// </summary>
  public static bool ObservationMode
  {
    get
    {
      _lock.EnterReadLock();
      try { return _observationMode; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _observationMode = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Режим обучения оператора (sticky): включается настроением «Учитель» (MoodId=4) на пульте, выключается любым другим валидным настроением стимула.
  /// Разрешает запись отзеркаливания на стадиях 2 и 4+ (на стадии 3 зеркало работает и без флага).
  /// </summary>
  public static bool TeachingMode
  {
    get
    {
      _lock.EnterReadLock();
      try { return _teachingMode; }
      finally { _lock.ExitReadLock(); }
    }
  }

  /// <summary>
  /// На текущем пульсе уже применена оценка оператора к полезности — затухание консолидации на этом пульсе не выполняется.
  /// </summary>
  public static bool AssessmentAppliedThisPulse
  {
    get
    {
      _lock.EnterReadLock();
      try { return _assessmentAppliedThisPulse; }
      finally { _lock.ExitReadLock(); }
    }
  }

  /// <summary>
  /// Обновляет sticky-флаг <see cref="TeachingMode"/> по настроению стимула с пульта (не ответа симбионта).
  /// </summary>
  public static void UpdateTeachingModeFromStimulusMood(int moodId)
  {
    _lock.EnterWriteLock();
    try
    {
      if (moodId == ActionsImagesSystem.TeacherMoodId)
        _teachingMode = true;
      else if (ActionsImagesSystem.IsValidMoodId(moodId))
        _teachingMode = false;
    }
    finally
    {
      _lock.ExitWriteLock();
    }
  }

  /// <summary>
  /// Флажок «авторитарное обучение подражанием» (ТЗ CadOps R4): независимый глобальный флаг,
  /// задаётся адаптером (Velum) с пульта — чекбоксом «авторитарное обучение подражанием».
  /// Гейт частоты перехвата UI, живого режима CAD-наблюдения (R7) и создания CAD-образов
  /// восприятия (R6/Q9). Не связан с <see cref="TeachingMode"/> (mood-аффект «Учитель»):
  /// настроение остаётся аффектом и не является выключателем CAD-обучения.
  /// </summary>
  public static bool TeachingSwitch
  {
    get
    {
      _lock.EnterReadLock();
      try { return _teachingSwitch; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _teachingSwitch = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>Сброс флага оценки в начале обработки пульса психики.</summary>
  public static void ResetAssessmentAppliedThisPulse()
  {
    _lock.EnterWriteLock();
    try { _assessmentAppliedThisPulse = false; }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>Отметить, что на этом пульсе была применена оценка оператора (±).</summary>
  public static void MarkAssessmentAppliedThisPulse()
  {
    _lock.EnterWriteLock();
    try { _assessmentAppliedThisPulse = true; }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>
  /// Внешняя среда хоста в режиме деградации (выставляет интеграционный хост по своим метрикам доступности).
  /// При true исходящие моторные действия симбионта не исполняются; входящие стимулы и запись гомеостаза от хоста допускаются.
  /// Не связан с авторитарной записью сенсоров и не подменяет <see cref="ObservationMode"/>.
  /// </summary>
  public static bool HostEnvironmentDegraded
  {
    get
    {
      _lock.EnterReadLock();
      try { return _hostEnvironmentDegraded; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _hostEnvironmentDegraded = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  /// <summary>
  /// Пульсовый дрейф параметров гомеостаза по полю Speed (задаётся при загрузке движка из конфигурации клиента).
  /// </summary>
  public static bool HomeostasisPulseSpeedDriftEnabled
  {
    get
    {
      _lock.EnterReadLock();
      try { return _homeostasisPulseSpeedDriftEnabled; }
      finally { _lock.ExitReadLock(); }
    }
    set
    {
      _lock.EnterWriteLock();
      try { _homeostasisPulseSpeedDriftEnabled = value; }
      finally { _lock.ExitWriteLock(); }
    }
  }

  #endregion

  #region Оценка оператора - Свойства и методы

  /// <summary>
  /// Оставшееся время ожидания оценки (в пульсах)
  /// </summary>
  public static int WaitingPeriodCountdown
  {
    get => _waitingPeriodCountdown;
    private set => _waitingPeriodCountdown = value;
  }

  /// <summary>
  /// Флаг ожидания оценки от оператора (true - ждем, false - не ждем)
  /// </summary>
  public static bool WaitingForOperatorEvaluation
  {
    get => _waitingForOperatorEvaluation;
    set => _waitingForOperatorEvaluation = value;
  }

  /// <summary>Автоматизм, по которому ждём ответ оператора (снимок из <see cref="StartWaitingForOperatorEvaluation(int, int)"/>).</summary>
  public static int AutomatizmIdWaitingForOperatorEvaluation => _automatizmIdWaitingForOperatorEvaluation;

  /// <summary>
  /// Состояние симбионта перед воздействием оператора (для оценки)
  /// </summary>
  public static HomeostasisState StateBeforeOperatorImpact
  {
    get => _stateBeforeOperatorImpact;
    set => _stateBeforeOperatorImpact = value;
  }

  /// <summary>
  /// Сохраняет снимок параметров для последующей оценки ответа оператора (вызывается при старте отслеживания автоматизма).
  /// </summary>
  public static void SetOperatorEvaluationParameterSnapshot(IReadOnlyDictionary<int, float> valuesByParameterId, int focusParameterId)
  {
    if (valuesByParameterId == null || valuesByParameterId.Count == 0)
    {
      _operatorEvalParameterSnapshotValid = false;
      _operatorEvalParameterValuesBefore = null;
      _operatorEvalFocusParameterId = 0;
      return;
    }

    _operatorEvalParameterValuesBefore = new Dictionary<int, float>(valuesByParameterId.Count);
    foreach (var kv in valuesByParameterId)
      _operatorEvalParameterValuesBefore[kv.Key] = kv.Value;
    _operatorEvalFocusParameterId = focusParameterId;
    _operatorEvalParameterSnapshotValid = true;
  }

  /// <summary>
  /// Снимок значений параметров «до ответа оператора» и фокус оценки; <paramref name="focusParameterId"/> — 0 если не задан.
  /// </summary>
  public static bool TryGetOperatorEvaluationParameterSnapshot(out IReadOnlyDictionary<int, float> valuesByParameterId, out int focusParameterId)
  {
    if (_operatorEvalParameterSnapshotValid && _operatorEvalParameterValuesBefore != null && _operatorEvalParameterValuesBefore.Count > 0)
    {
      valuesByParameterId = _operatorEvalParameterValuesBefore;
      focusParameterId = _operatorEvalFocusParameterId;
      return true;
    }

    valuesByParameterId = null;
    focusParameterId = 0;
    return false;
  }

  /// <summary>
  /// Время (пульс) последней оценки автоматизма оператором
  /// </summary>
  public static int LastAutomatizmEvaluationTime
  {
    get => _lastAutomatizmEvaluationTime;
    set => _lastAutomatizmEvaluationTime = value;
  }

  /// <summary>
  /// ЭТО НАСТРОЙКА, НЕ СБРАСЫВАТЬ! Период ожидания реакции оператора на действия автоматизма в пульсах
  /// </summary>
  public static int WaitingPeriodForActionsVal
  {
    get => _waitingPeriodForActionsVal;
    set => _waitingPeriodForActionsVal = value;
  }

  /// <summary>
  /// Порог тишины (пульсов без стимула с пульта) для события симбионта «долго без оператора» (резолвер типа темы мышления).
  /// </summary>
  public static int NoOperatorStimulusSilencePulses
  {
    get => _noOperatorStimulusSilencePulses;
    set => _noOperatorStimulusSilencePulses = value < 1 ? 1 : value;
  }

  /// <summary>
  /// Начать период ожидания оценки оператора
  /// </summary>
  public static void StartWaitingForOperatorEvaluation(int automatizmId)
  {
    StartWaitingForOperatorEvaluation(automatizmId, GlobalTimer.GlobalPulsCount);
  }

  /// <summary>
  /// Начать период ожидания оценки оператора с явным пульсом старта отсчёта.
  /// Нужно, когда окно переоткрывается после сброса индикаторов: дедлайн должен считаться
  /// от пульса запуска автоматизма, а не от текущего пульса.
  /// </summary>
  /// <param name="automatizmId">ID автоматизма, чей ответ ожидается.</param>
  /// <param name="startPulse">Пульс, от которого отсчитывается окно (пульс запуска автоматизма).</param>
  public static void StartWaitingForOperatorEvaluation(int automatizmId, int startPulse)
  {
    WaitingForOperatorEvaluation = true;
    _automatizmIdWaitingForOperatorEvaluation = automatizmId > 0 ? automatizmId : 0;
    LastRunAutomatizmPulsCount = startPulse > 0 ? startPulse : GlobalTimer.GlobalPulsCount;

    int elapsed = GlobalTimer.GlobalPulsCount - LastRunAutomatizmPulsCount;
    int remaining = GetEffectiveWaitingPeriodForActionsVal() - elapsed;
    WaitingPeriodCountdown = remaining > 0 ? remaining : 0;

    Logger.Info($"Начат период ожидания оценки оператора для автоматизма ID={automatizmId}, " +
                $"длительность={WaitingPeriodCountdown} пульсов");
  }

  /// <summary>
  /// Обновить обратный отсчет периода ожидания. Вызывается из UI-таймеров хостов (Velum/AIStudio)
  /// для отображения: остаток считается от <see cref="GlobalTimer"/>, а не вычитанием единицы за тик,
  /// иначе темп UI-таймера расходится с темпом пульса и отсчёт «провисает». Закрытие окна — за движком
  /// (гейт истечения и polling-оценка в <see cref="ISIDA.Psychic.PsychicSystem.ProcessPsychicPulse"/>),
  /// здесь состояние ожидания НЕ сбрасывается (см. случай 38).
  /// </summary>
  public static void UpdateWaitingPeriodCountdown()
  {
    if (!_waitingForOperatorEvaluation || LastRunAutomatizmPulsCount <= 0)
      return;

    int remaining = GetEffectiveWaitingPeriodForActionsVal()
        - (GlobalTimer.GlobalPulsCount - LastRunAutomatizmPulsCount);
    WaitingPeriodCountdown = remaining > 0 ? remaining : 0;
  }

  /// <summary>
  /// Принудительно завершить период ожидания оценки оператора
  /// </summary>
  public static void ForceStopWaitingForOperatorEvaluation()
  {
    ResetWaitingForOperatorEvaluation();
  }

  /// <summary>
  /// Очищает индикаторы цепочек и автоматизмов при остановке пульсации.
  /// (Стили и параметры сбрасываются в GomeostasSystem.ClearPulseRuntimeIndicators.)
  /// </summary>
  public static void ClearPulseIndicators()
  {
    IsAutomatizmChainActive = false;
    IsReflexChainActive = false;
    ResetAutomatizmInfo();
  }

  /// <summary>
  /// Активный автоматизм для привязки завершившегося мотора хостом: <see cref="AutomatizmInfoStillFresh"/>, но без
  /// требования открытого окна ожидания. Нужен как страховка: окно могут закрыть сбросом индикаторов пульсации,
  /// и тогда мотор остаётся без привязки к автоматизму (см. случай 39).
  /// </summary>
  public static int ResolveActiveAutomatizmIdForMotor()
  {
    var (activeId, activePulse) = GetAutomatizmInfo();
    return AutomatizmInfoStillFresh(activeId, activePulse) ? activeId : 0;
  }

  /// <summary>
  /// Сбросить состояние ожидания оценки оператора
  /// </summary>
  public static void ResetWaitingForOperatorEvaluation()
  {
    WaitingForOperatorEvaluation = false;
    WaitingPeriodCountdown = 0;
    LastRunAutomatizmPulsCount = 0;
    _automatizmIdWaitingForOperatorEvaluation = 0;
  }

  /// <summary>
  /// Резолвинг автоматизма, чей мотор завершился хостом: окно ожидания (если не просрочено) → активный
  /// автоматизм (если не просрочено) → 0. <see cref="AutomatizmIdWaitingForOperatorEvaluation"/> не сбрасывается
  /// по истечении окна, поэтому без проверки «окно живо» любой поздний мотор получает чужой автоматизм
  /// (см. случай 38).
  /// </summary>
  /// <returns>Идентификатор автоматизма, либо 0, если привязать мотор не к чему.</returns>
  public static int ResolveWaitingOperatorEvaluationAutomatizmId()
  {
    if (_waitingForOperatorEvaluation && IsEvaluationTime() && _automatizmIdWaitingForOperatorEvaluation > 0)
      return _automatizmIdWaitingForOperatorEvaluation;

    var (activeId, activePulse) = GetAutomatizmInfo();
    if (AutomatizmInfoStillFresh(activeId, activePulse))
      return activeId;

    return 0;
  }

  /// <summary>
  /// Снимок активного автоматизма (см. <see cref="UpdateAutomatizmInfo"/>) ещё не просрочен: пульс запуска не в будущем
  /// и не старше периода ожидания. Общий предикат для резолвинга мотора и его страховочного варианта.
  /// </summary>
  private static bool AutomatizmInfoStillFresh(int activeId, int activePulse)
  {
    if (activeId <= 0 || activePulse <= 0)
      return false;

    int timeSince = GlobalTimer.GlobalPulsCount - activePulse;
    return timeSince >= 0 && timeSince <= GetEffectiveWaitingPeriodForActionsVal();
  }

  /// <summary>
  /// Проверить, является ли текущий момент временем оценки предыдущего автоматизма
  /// </summary>
  public static bool IsEvaluationTime()
  {
    if (!_waitingForOperatorEvaluation || LastRunAutomatizmPulsCount <= 0)
      return false;

    int period = GetEffectiveWaitingPeriodForActionsVal();
    int currentPulse = GlobalTimer.GlobalPulsCount;
    int timeSinceAutomatizm = currentPulse - LastRunAutomatizmPulsCount;

    // Только если мы активно ждем и время в пределах ожидания.
    // timeSince == 0 — «тот же пульс, что и запуск»: окно уже живо (мотор мог завершиться в этом же пульсе),
    // поэтому граница включительная; истечение окна ловится отдельным гейтом timeSince > period.
    return timeSinceAutomatizm <= period &&
           timeSinceAutomatizm >= 0;
  }

  /// <summary>
  /// Окно для ответа оператора с пульта при активном ожидании оценки: те же границы пульсов, что и у
  /// <see cref="IsEvaluationTime"/>, но допускается <c>timeSince == 0</c> (второй стимул в том же глобальном
  /// пульсе после эхо — сценарий до <see cref="ISIDA.Psychic.PsychicSystem.ProcessPsychicPulse"/>).
  /// </summary>
  public static bool IsOperatorResponseWithinWaitingWindow()
  {
    if (!_waitingForOperatorEvaluation || LastRunAutomatizmPulsCount <= 0)
      return false;

    int period = GetEffectiveWaitingPeriodForActionsVal();
    int timeSince = GlobalTimer.GlobalPulsCount - LastRunAutomatizmPulsCount;
    return timeSince >= 0 && timeSince <= period;
  }

  #endregion

  #region Вербальные образы - Свойства и методы

  /// <summary>
  /// ID текущего активного вербального образа 
  /// </summary>
  public static int CurActiveVerbalId
  {
    get => _curActiveVerbalId;
    set => _curActiveVerbalId = value;
  }

  /// <summary>
  /// ID текущего активного образа команды
  /// </summary>
  public static int CurActiveCommandId
  {
    get => _curActiveCommandId;
    set => _curActiveCommandId = value;
  }

  #endregion

  #region Контекст стимула с пульта (для ОР1 / эхо на 2-й стадии)

  private static int _currentStimulusActionsImageId = 0;
  private static List<int> _currentStimulusActionIdList = new List<int>();
  private static int _currentStimulusToneId = 0;
  private static int _currentStimulusMoodId = 0;

  /// <summary>ID образа действий текущего стимула с пульта (устанавливается перед вызовом ОР1)</summary>
  public static int CurrentStimulusActionsImageId { get => _currentStimulusActionsImageId; set => _currentStimulusActionsImageId = value; }

  /// <summary>Список ID действий текущего стимула с пульта</summary>
  public static List<int> CurrentStimulusActionIdList { get => _currentStimulusActionIdList; set => _currentStimulusActionIdList = value ?? new List<int>(); }

  /// <summary>Тон текущего стимула с пульта</summary>
  public static int CurrentStimulusToneId { get => _currentStimulusToneId; set => _currentStimulusToneId = value; }

  /// <summary>Настроение текущего стимула с пульта</summary>
  public static int CurrentStimulusMoodId { get => _currentStimulusMoodId; set => _currentStimulusMoodId = value; }

  #endregion

  #region Буферы стимулов для темы мышления (пульс)

  private static int _stimulusAgentEventPulse;
  private static int _stimulusAgentEventCode;
  private static int _stimulusInfluencePulse;
  private static readonly List<int> _stimulusInfluenceActionIds = new List<int>();
  private static int _resolvedThinkingThemeTypeId;

  /// <summary>Пульс последнего стимула с пульта (NotifyStimulus / SensorActivation). Для события «долго без оператора».</summary>
  private static int _lastPultStimulusGlobalPulse;

  /// <summary>Тип темы, выбранный в начале текущего пульса (по стимулам предыдущего пульса).</summary>
  public static int ResolvedThinkingThemeTypeId
  {
    get { _lock.EnterReadLock(); try { return _resolvedThinkingThemeTypeId; } finally { _lock.ExitReadLock(); } }
    set { _lock.EnterWriteLock(); try { _resolvedThinkingThemeTypeId = value; } finally { _lock.ExitWriteLock(); } }
  }

  /// <summary>Зафиксировать код события симбионта на текущем глобальном пульсе (последнее значение перезаписывает предыдущее).</summary>
  public static void RecordStimulusAgentEvent(int eventCode)
  {
    if (eventCode <= 0) return;
    _lock.EnterWriteLock();
    try
    {
      _stimulusAgentEventPulse = GlobalTimer.GlobalPulsCount;
      _stimulusAgentEventCode = eventCode;
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>Записать событие симбионта, если на этом пульсе ещё не зафиксировано другое (не перезаписывает).</summary>
  public static bool TryRecordStimulusAgentEvent(int eventCode)
  {
    if (eventCode <= 0) return false;
    _lock.EnterWriteLock();
    try
    {
      int p = GlobalTimer.GlobalPulsCount;
      if (_stimulusAgentEventPulse == p && _stimulusAgentEventCode > 0)
        return false;
      _stimulusAgentEventPulse = p;
      _stimulusAgentEventCode = eventCode;
      return true;
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>Глобальный пульс последнего стимула с пульта (0 — ещё не было).</summary>
  public static int LastPultStimulusGlobalPulse
  {
    get { _lock.EnterReadLock(); try { return _lastPultStimulusGlobalPulse; } finally { _lock.ExitReadLock(); } }
  }

  /// <summary>Обновить отметку последнего стимула с пульта (вызывать при реальном воздействии оператора).</summary>
  public static void UpdateLastPultStimulusPulse(int pulse)
  {
    if (pulse <= 0) return;
    _lock.EnterWriteLock();
    try { _lastPultStimulusGlobalPulse = pulse; }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>Зафиксировать воздействия с пульта на текущем пульсе (список накапливается без дубликатов).</summary>
  public static void RecordStimulusInfluenceActions(IEnumerable<int> actionIds)
  {
    if (actionIds == null) return;
    int pulse = GlobalTimer.GlobalPulsCount;
    _lock.EnterWriteLock();
    try
    {
      if (_stimulusInfluencePulse != pulse)
      {
        _stimulusInfluencePulse = pulse;
        _stimulusInfluenceActionIds.Clear();
      }
      foreach (int id in actionIds)
      {
        if (id > 0 && !_stimulusInfluenceActionIds.Contains(id))
          _stimulusInfluenceActionIds.Add(id);
      }
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>Снимок буферов стимулов для резолва темы в начале пульса.</summary>
  public static void TakeStimulusSnapshotForThemeResolution(
      out int eventPulse,
      out int eventCode,
      out int influencePulse,
      out IReadOnlyList<int> influenceIds)
  {
    _lock.EnterReadLock();
    try
    {
      eventPulse = _stimulusAgentEventPulse;
      eventCode = _stimulusAgentEventCode;
      influencePulse = _stimulusInfluencePulse;
      influenceIds = _stimulusInfluenceActionIds.Count > 0
        ? (IReadOnlyList<int>)_stimulusInfluenceActionIds.ToArray()
        : Array.Empty<int>();
    }
    finally { _lock.ExitReadLock(); }
  }

  /// <summary>Сброс буферов события/воздействий после выбора темы в начале пульса.</summary>
  public static void ClearStimulusBuffersAfterThemeResolution()
  {
    _lock.EnterWriteLock();
    try
    {
      _stimulusAgentEventPulse = 0;
      _stimulusAgentEventCode = 0;
      _stimulusInfluencePulse = 0;
      _stimulusInfluenceActionIds.Clear();
    }
    finally { _lock.ExitWriteLock(); }
  }

  #endregion

  #region Давление метрик среды (для лога / UI)

  /// <summary>Запись давления или отпускания метрики среды на пульсе.</summary>
  public sealed class EnvironmentProbeLogEntry
  {
    /// <summary>ID метрики среды из InfluenceActions.dat.</summary>
    public int ActionId { get; set; }
    /// <summary>Величина из справочника со знаком: «+» — давление, «−» — отпускание.</summary>
    public int SignedMagnitude { get; set; }
  }

  private static int _environmentProbePulse;
  private static readonly List<EnvironmentProbeLogEntry> _environmentProbeEntries = new List<EnvironmentProbeLogEntry>();

  /// <summary>Зафиксировать давление метрики среды (величина из справочника со знаком «+»).</summary>
  public static void RecordEnvironmentProbePressure(int actionId)
  {
    if (actionId <= 0 || !InfluenceActionSystem.IsInitialized)
      return;
    int magnitude = InfluenceActionSystem.Instance.GetInfluenceMagnitudeSum(actionId);
    if (magnitude > 0)
      RecordEnvironmentProbeAction(actionId, magnitude);
  }

  /// <summary>Зафиксировать отпускание метрики среды (величина из справочника со знаком «−»).</summary>
  public static void RecordEnvironmentProbeRelease(int actionId)
  {
    if (actionId <= 0 || !InfluenceActionSystem.IsInitialized)
      return;
    int magnitude = InfluenceActionSystem.Instance.GetInfluenceMagnitudeSum(actionId);
    if (magnitude > 0)
      RecordEnvironmentProbeAction(actionId, -magnitude);
  }

  /// <summary>Зафиксировать метрику среды на текущем глобальном пульсе (накапливается без дубликатов id).</summary>
  public static void RecordEnvironmentProbeAction(int actionId, int signedMagnitude)
  {
    if (actionId <= 0 || signedMagnitude == 0)
      return;
    int pulse = GlobalTimer.GlobalPulsCount;
    _lock.EnterWriteLock();
    try
    {
      if (_environmentProbePulse != pulse)
      {
        _environmentProbePulse = pulse;
        _environmentProbeEntries.Clear();
      }
      int idx = _environmentProbeEntries.FindIndex(e => e.ActionId == actionId);
      if (idx >= 0)
        _environmentProbeEntries[idx].SignedMagnitude = signedMagnitude;
      else
        _environmentProbeEntries.Add(new EnvironmentProbeLogEntry { ActionId = actionId, SignedMagnitude = signedMagnitude });
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>Снимок давления метрик среды для указанного глобального пульса (пустой, если на пульсе не было воздействий).</summary>
  public static bool TryGetEnvironmentProbeEntriesForPulse(int pulse, out EnvironmentProbeLogEntry[] entries)
  {
    entries = Array.Empty<EnvironmentProbeLogEntry>();
    if (pulse <= 0)
      return false;
    _lock.EnterReadLock();
    try
    {
      if (_environmentProbePulse != pulse || _environmentProbeEntries.Count == 0)
        return false;
      entries = _environmentProbeEntries
          .Select(e => new EnvironmentProbeLogEntry { ActionId = e.ActionId, SignedMagnitude = e.SignedMagnitude })
          .ToArray();
      return entries.Length > 0;
    }
    finally { _lock.ExitReadLock(); }
  }

  #endregion

  #region Явные учительские воздействия (поощрить / наказать)

  private static int _teacherRewardInfluenceId;
  private static int _teacherPunishInfluenceId;

  /// <summary>ID воздействия «поощрить» (0 = не настроено). Движок исключает его из создания автоматизмов.</summary>
  public static int TeacherRewardInfluenceId => _teacherRewardInfluenceId;

  /// <summary>ID воздействия «наказать» (0 = не настроено). Движок исключает его из создания автоматизмов.</summary>
  public static int TeacherPunishInfluenceId => _teacherPunishInfluenceId;

  /// <summary>
  /// Установить явные учительские воздействия (поощрить / наказать).
  /// 0 = не настроено (по умолчанию, автоматизмы создаются по всем триггерам).
  /// </summary>
  public static void SetTeacherInfluenceIds(int rewardInfluenceId, int punishInfluenceId)
  {
    _lock.EnterWriteLock();
    try
    {
      _teacherRewardInfluenceId = rewardInfluenceId;
      _teacherPunishInfluenceId = punishInfluenceId;
    }
    finally { _lock.ExitWriteLock(); }
  }

  /// <summary>
  /// Проверяет, является ли заданный actionId одним из явных учительских воздействий.
  /// Возвращает true, если actionId совпадает с настроенным поощрением или наказанием (и он > 0).
  /// </summary>
  public static bool IsTeacherInfluenceId(int actionId)
  {
    _lock.EnterReadLock();
    try
    {
      return (actionId > 0 && actionId == _teacherRewardInfluenceId) ||
             (actionId > 0 && actionId == _teacherPunishInfluenceId);
    }
    finally { _lock.ExitReadLock(); }
  }

  #endregion
}