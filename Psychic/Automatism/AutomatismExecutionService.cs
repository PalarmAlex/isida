using ISIDA.Actions;
using ISIDA.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using static ISIDA.Actions.AdaptiveActionsSystem;
using static ISIDA.Psychic.Automatism.ActionsImagesSystem;

namespace ISIDA.Psychic.Automatism
{
  /// <summary>
  /// Сервис выполнения действий автоматизмов
  /// </summary>
  public sealed class AutomatismExecutionService : IDisposable
  {
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private readonly AdaptiveActionsSystem _adaptiveActionsSystem;
    private readonly ActionsImagesSystem _actionsImagesSystem;
    private AutomatizmSystem _automatizmSystem;
    private PsychicSystem _psychicSystem;
    private ResearchLogger _researchLogger;
    private bool _disposed = false;

    #region Инициализация

    private static AutomatismExecutionService _instance;

    /// <summary>
    /// Глобальный экземпляр сервиса выполнения действий автоматизмов
    /// </summary>
    public static AutomatismExecutionService Instance => _instance ??
        throw new InvalidOperationException("AutomatismExecutionService не инициализирован.");

    /// <summary>
    /// Флаг инициализации класса
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Инициализирует глобальный экземпляр сервиса выполнения действий автоматизмов
    /// </summary>
    public static void InitializeInstance(
        AdaptiveActionsSystem adaptiveActionsSystem,
        ActionsImagesSystem actionsImagesSystem)
    {
      if (_instance != null)
        throw new InvalidOperationException("AutomatismExecutionService уже инициализирован.");

      _instance = new AutomatismExecutionService(adaptiveActionsSystem, actionsImagesSystem);
    }

    /// <summary>
    /// Вторичная инициализация с зависимостями от систем психики
    /// </summary>
    public static void InitializeWithDependencies(
        AutomatizmSystem automatizmSystem,
        PsychicSystem psychicSystem,
        AutomatizmChainsSystem automatizmChainsSystem,
        ResearchLogger researchLogger = null)
    {
      if (_instance == null)
        throw new InvalidOperationException("AutomatismExecutionService должен быть сначала инициализирован через InitializeInstance()");

      _instance.SetDependencies(automatizmSystem, psychicSystem);
      _instance.SetAutomatizmChainsSystem(automatizmChainsSystem);
      _instance.SetResearchLogger(researchLogger);
    }

    private AutomatismExecutionService(
        AdaptiveActionsSystem adaptiveActionsSystem,
        ActionsImagesSystem actionsImagesSystem)
    {
      _adaptiveActionsSystem = adaptiveActionsSystem ??
          throw new ArgumentNullException(nameof(adaptiveActionsSystem));
      _actionsImagesSystem = actionsImagesSystem ??
          throw new ArgumentNullException(nameof(actionsImagesSystem));

      _reflexActionDuration = _adaptiveActionsSystem.ReflexActionDisplayDuration;

      _automatizmSystem = null;
      _psychicSystem = null;
    }

    /// <summary>
    /// Устанавливает зависимости от систем психики
    /// </summary>
    private void SetDependencies(
        AutomatizmSystem automatizmSystem,
        PsychicSystem psychicSystem)
    {
      _automatizmSystem = automatizmSystem ??
          throw new ArgumentNullException(nameof(automatizmSystem));
      _psychicSystem = psychicSystem ??
          throw new ArgumentNullException(nameof(psychicSystem));
    }

    /// <summary>
    /// Проверяет, установлены ли все зависимости
    /// </summary>
    public bool AreDependenciesSet =>
        _automatizmSystem != null &&
        _psychicSystem != null;

    /// <summary>
    /// Проверяет, доступны ли цепочки автоматизмов
    /// </summary>
    public bool AreChainsAvailable =>
        AppGlobalState.EvolutionStage >= 2 && _automatizmChainsSystem != null;

    /// <summary>
    /// Устанавливает систему цепочек автоматизмов
    /// </summary>
    public void SetAutomatizmChainsSystem(AutomatizmChainsSystem automatizmChainsSystem)
    {
      _automatizmChainsSystem = automatizmChainsSystem ??
          throw new ArgumentNullException(nameof(automatizmChainsSystem));
    }

    /// <summary>
    /// Устанавливает логгер для записи цепочек
    /// </summary>
    public void SetResearchLogger(ResearchLogger researchLogger)
    {
      _researchLogger = researchLogger;
    }

    #endregion

    /// <summary>
    /// Обрабатывает пульс для активных цепочек автоматизмов
    /// </summary>
    public void ProcessAutomatizmChainsPulse(int pulseCount)
    {
      // Проверяем отложенную активацию цепочки
      if (_pendingChainActivation != null &&
          pulseCount >= _pendingChainActivation.StartPulse + _reflexActionDuration)
      {
        StartAutomatizmChain(_pendingChainActivation.ChainId, pulseCount);
        _pendingChainActivation = null;
        return;
      }

      // Нет активной цепочки или цепочки недоступны
      if (!AreChainsAvailable || _activeChain == null)
        return;

      // Проверка на смену условий
      if (AppGlobalState.IsNewConditions)
      {
        // R15: активная цепочка в режиме исполнения не прерывается сменой условий до завершения
        // текущего звена — иначе разбор/обучение сбивает только что собранную цепочку.
        if (_activeChain.IsCadExecution)
          return;

        StopCurrentAutomatizmChain(pulseCount);
        Logger.Info($"Цепочка автоматизмов завершена из-за смены условий");
        return;
      }

      var chain = _activeChain;

      // Если цепочка ожидает результат, проверяем, не пора ли выбрать следующее звено
      if (chain.IsWaitingForResult)
      {
        // Режим исполнения CAD-звена (ТЗ CadOps R12): вердикт приходит от хоста позже окна
        // отображения действия, поэтому стадийный дефолт неприменим, пока вердикт не пришёл.
        if (chain.IsCadExecution && !chain.OperatorEvaluated)
        {
          if (pulseCount < chain.LastStepPulse + CadExecutionHardLimitPulses)
            return;

          Logger.Info($"CadOps-звено {_activeChain.CurrentLinkId} цепочки {chain.ChainId}: " +
                      $"вердикт хоста не получен за {CadExecutionHardLimitPulses} пульсов — звено закрывается дефолтом");
        }

        // Проверяем, истекло ли время ожидания оценки
        if (pulseCount >= chain.LastStepPulse + _reflexActionDuration)
        {
          int finalEvaluation;

          // На стадии 2 дефолт 0 (без изменения Usefulness), иначе +1
          int defaultEvaluation = AppGlobalState.EvolutionStage == 2 ? 0 : 1;

          // Если оператор не дал ни одной оценки, используем дефолт
          if (!chain.OperatorEvaluated)
          {
            finalEvaluation = defaultEvaluation;
            Logger.Info($"Время ожидания оценки истекло, оператор не менял переключатель, установлена полезность={finalEvaluation}");
          }
          else
          {
            // Используем ПОСЛЕДНЮЮ оценку оператора
            finalEvaluation = chain.LastEvaluation.Value;
            Logger.Info($"Время ожидания оценки истекло, используется последняя оценка: {finalEvaluation}");
          }

          // Обновляем полезность звена в системе
          _automatizmChainsSystem.UpdateLinkUsefulness(chain.ChainId, chain.CurrentLinkId, finalEvaluation);

          // Выбираем следующее звено на основе финальной оценки
          var nextStep = _automatizmChainsSystem.GetNextChainStepData(chain.ChainId, finalEvaluation);

          if (nextStep.ChainCompleted)
            StopCurrentAutomatizmChain(pulseCount);
          else
          {
            // Переходим к следующему звену
            chain.CurrentLinkId = nextStep.NextLinkId;
            chain.LastStepPulse = pulseCount;
            chain.IsWaitingForResult = false;

            // Сбрасываем оценку для нового звена
            chain.LastEvaluation = null;

            // Выполняем следующее звено
            ExecuteChainLink(pulseCount);
          }
        }
      }
      // Если не ожидает результат, запускаем следующее звено
      else if (pulseCount >= chain.LastStepPulse + _reflexActionDuration)
        ExecuteChainLink(pulseCount);
    }

    #region Выполнение автоматизмов

    /// <summary>
    /// Выполняет автоматизм по его ID
    /// </summary>
    /// <remarks>
    /// Предусловия исполнения (сон, деградация среды, полезность, наличие образа и его содержимого)
    /// проверяются один раз в <see cref="AutomatizmExecutionGate"/> на входе
    /// <see cref="PsychicSystem.ExecuteAutomatizm(Automatizm, bool)"/>. Здесь остаются только те
    /// проверки, которые относятся к самому исполнению (зависимости сервиса и разрешение действия
    /// по ID в системе), чтобы не дублировать классификацию причин отказа.
    /// </remarks>
    /// <param name="automatizmId">ID автоматизма.</param>
    /// <param name="echoCommentary">Признак эхо-комментария стадии 3.</param>
    /// <param name="level">Уровень, породивший действие (0 — штатный, 1–3 — осмысление/мышление).</param>
    /// <returns>Успех исполнения и сообщение об ошибке.</returns>
    private (bool Success, string ErrorMessage) ExecuteAutomatizm(int automatizmId, bool echoCommentary = false, int level = 0)
    {
      try
      {
        if (!AreDependenciesSet)
          return (false, "Зависимости AutomatismExecutionService не установлены. Вызовите InitializeWithDependencies()");

        var automatizm = _automatizmSystem.GetAutomatizmById(automatizmId);

        if (automatizm == null)
          return (false, $"Автоматизм с ID {automatizmId} не найден");

        var actionsImage = _actionsImagesSystem.GetActionsImage(automatizm.ActionsImageID);
        if (actionsImage == null)
          return (false, $"Не найден образ действий ID={automatizm.ActionsImageID} для автоматизма {automatizmId}");

        int phraseId = actionsImage.PhraseIdList?.FirstOrDefault() ?? 0;
        var actionIds = actionsImage.ActIdList?.ToList() ?? new List<int>();

        bool isVerbalResponse = phraseId > 0;

        // Звено CadOps-цепочки (ТЗ CadOps R10): образ рецепта дельты не содержит ни моторных
        // действий, ни фразы, а носителем слайса служат Params. Действие-носитель нужно, чтобы
        // хост увидел параметры в активном действии (ApplyAction переносит imageParams).
        bool isCadLink = CadOpsLinkContract.IsCadLinkParams(actionsImage.Params);

        if (!actionIds.Any())
        {
          if (!isVerbalResponse && !isCadLink)
            return (false, $"Автоматизм {automatizmId} не содержит связанных действий");

          if (_adaptiveActionsSystem.DefaultAdaptiveActionId <= 0)
            return (false, isCadLink
                ? "Невозможно запустить звено CadOps: не задано действие-носитель по умолчанию"
                : "Невозможно выполнить вербальный автоматизм: не задано действие по умолчанию");

          // Фраза или CAD-звено без моторного действия — через действие по умолчанию.
          actionIds.Add(_adaptiveActionsSystem.DefaultAdaptiveActionId);
        }

        var activationSource = AutomatizmExecutionGate.ResolveActivationSource(level, isVerbalResponse);

        // Эхо-комментарий стадии 3: действие присутствует (для рецепта), но VELUM не должен его диспатчить —
        // источник помечается специально, RecipeDispatcher пропускает выполнение рецепта. Фраза-комментарий
        // при этом отображается штатно (тон/настроение идут через actionImageIdForToneMood, не через источник).
        if (echoCommentary)
          activationSource = ActionActivationSource.AutomatizmEchoCommentary;

        int actionImageIdForToneMood = isVerbalResponse ? automatizm.ActionsImageID : 0;
        return ExecuteAdaptiveActions(actionIds, activationSource, automatizmId, phraseId, actionImageIdForToneMood, actionsImage.Params);
      }
      catch (Exception ex)
      {
        return (false, $"Ошибка выполнения автоматизма {automatizmId}: {ex.Message}");
      }
    }

    /// <summary>
    /// Метод выполнения автоматизма с поддержкой цепочек.
    /// Момент отложенного старта цепочки привязывается к <see cref="GlobalTimer.GlobalPulsCount"/> (а не к устаревшему
    /// <c>PulseCount</c> психики), т.к. сценарий может вызвать активацию до <c>ProcessPsychicPulse</c> на том же пульсе.
    /// </summary>
    /// <param name="automatizmId">ID автоматизма.</param>
    /// <param name="echoCommentary">Признак эхо-комментария стадии 3.</param>
    /// <param name="level">Уровень, породивший действие (0 — штатный, 1–3 — осмысление/мышление).</param>
    /// <returns>Успех исполнения, сообщение и признак запущенной цепочки.</returns>
    public (bool Success, string ErrorMessage, bool ChainActivated) ExecuteAutomatizmWithChains(int automatizmId, bool echoCommentary = false, int level = 0)
    {
      int chainSchedulePulse = GlobalTimer.GlobalPulsCount;

      StopCurrentAutomatizmChain(chainSchedulePulse);
      _pendingChainActivation = null;

      // Стартовый автоматизм цепочки (ТЗ CadOps R7/R12) — триггер запуска, а не мотор: его образ
      // и есть рецепт дельты первого звена, поэтому отдельное исполнение мотора задвоило бы
      // реплей первого звена. Мотор исполняет звено цепочки, автоматизм лишь открывает цепочку.
      int startChainId = ResolveStartChainId(automatizmId);
      if (startChainId > 0)
      {
        _pendingChainActivation = new PendingChainActivation
        {
          ChainId = startChainId,
          StartPulse = chainSchedulePulse,
          StartAutomatizmId = automatizmId
        };

        Logger.Info($"Автоматизм {automatizmId} — стартовый для цепочки {startChainId}: " +
            "мотор не исполняется, запуск цепочки запланирован");

        return (true, string.Empty, true);
      }

      var result = ExecuteAutomatizm(automatizmId, echoCommentary, level);

      if (!result.Success)
        return (false, result.ErrorMessage, false);

      var automatizm = _automatizmSystem.GetAutomatizmById(automatizmId);
      if (automatizm == null || automatizm.NextID <= 0)
        return (true, result.ErrorMessage, false);

      // Проверяем существование цепочки
      var chain = _automatizmChainsSystem.GetChain(automatizm.NextID);
      if (chain == null || chain.StartAutomatizmId != automatizmId)
        return (true, result.ErrorMessage, false);

      // Подготавливаем данные для запуска цепочки, но не запускаем сразу
      _pendingChainActivation = new PendingChainActivation
      {
        ChainId = automatizm.NextID,
        StartPulse = chainSchedulePulse,
        StartAutomatizmId = automatizmId
      };

      return (true, result.ErrorMessage, true);
    }

    /// <summary>
    /// Выполняет последовательность моторных действий автоматизма
    /// </summary>
    /// <param name="actionIds">Список ID действий для выполнения</param>
    /// <param name="activationSource">Источник активации (автоматизм, вербальный ответ и т.д.)</param>
    /// <param name="automatizmId">ID автоматизма (0 для цепочек)</param>
    /// <param name="phraseId">ID фразы при вербальном ответе</param>
    /// <param name="actionImageIdForToneMood">ID образа действий автоматизма для отображения тона/настроения (при вербальном ответе)</param>
    /// <param name="imageParams">Параметры из образа действий (<see cref="ActionsImagesSystem.ActionsImage.Params"/>);
    /// переносятся в активное действие для хоста-среды. null = без параметров.</param>
    public (bool Success, string ErrorMessage) ExecuteAdaptiveActions(
        List<int> actionIds,
        ActionActivationSource activationSource,
        int automatizmId = 0,
        int phraseId = 0,
        int actionImageIdForToneMood = 0,
        Dictionary<string, string> imageParams = null)
    {
      if (actionIds == null || !actionIds.Any())
        return (false, "Нет действий для выполнения");

      if (!AreDependenciesSet)
        return (false, "Зависимости AutomatismExecutionService не установлены. Вызовите InitializeWithDependencies()");

      var results = new List<string>();
      var successfulActions = new List<int>();

      foreach (var actionId in actionIds)
      {
        try
        {
          var action = _adaptiveActionsSystem.GetAllAdaptiveActions()
              .FirstOrDefault(a => a.Id == actionId);

          if (action != null)
          {
            action.ActivationSource = activationSource;
            action.ActivationPulse = GlobalTimer.GlobalPulsCount;
          }

          bool applied = _adaptiveActionsSystem.ApplyAction(actionId, phraseId, actionImageIdForToneMood, imageParams);
          if (applied)
          {
            successfulActions.Add(actionId);
            results.Add($"Действие {actionId} выполнено успешно (Источник: {activationSource})");
          }
          else
            results.Add($"Действие {actionId} не может быть применено");
        }
        catch (Exception ex)
        {
          results.Add($"Ошибка выполнения действия {actionId}: {ex.Message}");
        }
      }

      if (successfulActions.Any() && automatizmId > 0)
        UpdateAutomatizmStatistics(automatizmId, successfulActions.Count == actionIds.Count);

      string message = successfulActions.Any()
          ? $"Успешно выполнено {successfulActions.Count} из {actionIds.Count} действий: {string.Join("; ", results)}"
          : $"Ни одно действие не выполнено: {string.Join("; ", results)}";

      return (successfulActions.Any(), message);
    }

    /// <summary>
    /// Обновляет статистику выполнения автоматизма
    /// </summary>
    private void UpdateAutomatizmStatistics(int automatizmId, bool success)
    {
      // Count на стадиях 2–3 наращивается только при консолидации (оценка оператора ≥ 0), не при каждом выполнении.
    }

    #endregion

    #region Поля и класссы для управления цепочками автоматизмов

    private AutomatizmChainsSystem _automatizmChainsSystem;
    private ActiveAutomatizmChain _activeChain = null;
    private PendingChainActivation _pendingChainActivation = null;
    private int _reflexActionDuration = 0;

    /// <summary>
    /// Жёсткий предел ожидания вердикта хоста для CAD-звена, пульсов (ТЗ CadOps R12).
    /// Страховка от зависшего звена: если хост не сообщил вердикт (SolidWorks недоступен,
    /// реплей упал до сверки), окно ожидания закрывается стадийным дефолтом.
    /// </summary>
    private const int CadExecutionHardLimitPulses = 60;

    /// <summary>
    /// Активная цепочка автоматизмов
    /// </summary>
    private class ActiveAutomatizmChain
    {
      public int ChainId { get; set; }
      public int CurrentLinkId { get; set; }
      public int StartPulse { get; set; }
      public int LastStepPulse { get; set; }
      public List<int> CompletedActions { get; set; } = new List<int>();
      public bool IsWaitingForResult { get; set; }
      /// <summary>
      /// Текущее звено исполняется хостом (CadOps-слайс, ТЗ CadOps R10): вердикт приходит извне,
      /// окно ожидания не закрывается по таймауту отображения действия и не сбрасывается сменой условий.
      /// </summary>
      public bool IsCadExecution { get; set; }
      /// <summary>Состояние гомеостаза на момент начала ожидания (для оценки по эффекту стимула)</summary>
      public int StateAtWaitStart { get; set; }
      /// <summary>
      /// ID стартового автоматизма цепочки (0 — неизвестен). Хост исполняет мотор по этому ID:
      /// вердикт реплея приходит на автоматизме, а оценка нужна звену (ТЗ CadOps R10/R12).
      /// </summary>
      public int StartAutomatizmId { get; set; }
      /// <summary>Была ли оценка задана (по стимулу или по таймауту с дефолтом)</summary>
      public bool OperatorEvaluated => LastEvaluation.HasValue;
      public int? LastEvaluation { get; set; }
    }

    private class PendingChainActivation
    {
      public int ChainId { get; set; }
      public int StartPulse { get; set; }
      public int StartAutomatizmId { get; set; }
    }

    #endregion

    #region Методы активации цепочек автоматизмов

    /// <summary>
    /// Определяет, является ли автоматизм стартовым для цепочки: <c>NextID</c> указывает на
    /// существующую цепочку, и в ней <c>StartAutomatizmId</c> совпадает с этим автоматизмом.
    /// </summary>
    /// <param name="automatizmId">ID автоматизма.</param>
    /// <returns>ID цепочки; 0 — автоматизм не стартовый (или цепочки недоступны).</returns>
    private int ResolveStartChainId(int automatizmId)
    {
      if (!AreChainsAvailable || _automatizmChainsSystem == null)
        return 0;

      var automatizm = _automatizmSystem.GetAutomatizmById(automatizmId);
      if (automatizm == null || automatizm.NextID <= 0)
        return 0;

      var chain = _automatizmChainsSystem.GetChain(automatizm.NextID);
      if (chain == null || chain.StartAutomatizmId != automatizmId)
        return 0;

      return automatizm.NextID;
    }

    /// <summary>
    /// Проверяет и активирует цепочку автоматизмов для указанного автоматизма
    /// </summary>
    public (bool Activated, int ChainId) TryActivateChainForAutomatizm(int automatizmId, int pulseCount)
    {
      if (!AreChainsAvailable || !AreDependenciesSet)
        return (false, 0);

      // Если уже есть активная цепочка - не активируем новую
      if (_activeChain != null)
        return (false, 0);

      var automatizm = _automatizmSystem.GetAutomatizmById(automatizmId);
      if (automatizm == null || automatizm.NextID <= 0)
        return (false, 0);

      // Проверяем существование цепочки
      var chain = _automatizmChainsSystem.GetChain(automatizm.NextID);
      if (chain == null)
        return (false, 0);

      // Проверяем, что цепочка связана с этим автоматизмом
      if (chain.StartAutomatizmId != automatizmId)
        return (false, 0);

      return StartAutomatizmChain(automatizm.NextID, pulseCount);
    }

    /// <summary>
    /// Запускает цепочку автоматизмов
    /// </summary>
    private (bool Activated, int ChainId) StartAutomatizmChain(int chainId, int pulseCount)
    {
      if (!_automatizmChainsSystem.StartChain(chainId))
        return (false, 0);

      // Останавливаем предыдущую цепочку, если была
      if (_activeChain != null)
        StopCurrentAutomatizmChain(pulseCount);

      _activeChain = new ActiveAutomatizmChain
      {
        ChainId = chainId,
        StartPulse = pulseCount,
        LastStepPulse = pulseCount,
        LastEvaluation = null,
        CurrentLinkId = _automatizmChainsSystem.GetCurrentChainLink(chainId),
        StateAtWaitStart = (int)AppGlobalState.CurrentOverallState,
        StartAutomatizmId = _automatizmChainsSystem.GetChain(chainId)?.StartAutomatizmId ?? 0
      };

      AppGlobalState.IsAutomatizmChainActive = true;
      Logger.Info($"Запущена цепочка автоматизмов {chainId}");

      // Регистрируем цепочку для логирования
      _researchLogger?.RegisterActiveChain(chainId, $"AutomatizmChain_{chainId}", "Automatizm");

      // Сразу выполняем первый шаг (логирование произойдет там)
      ExecuteChainLink(pulseCount);

      return (true, chainId);
    }

    /// <summary>
    /// Выполняет звено цепочки. Звенья с ChainUsefulness &lt; 0 не выполняются — переход по FailureNextLink.
    /// </summary>
    private void ExecuteChainLink(int pulseCount)
    {
      if (_activeChain == null)
        return;

      // Пропуск звеньев с отрицательной полезностью (ветвление 3.1)
      var (canExecute, linkId) = _automatizmChainsSystem.TrySkipToExecutableLink(_activeChain.ChainId);
      if (!canExecute)
      {
        StopCurrentAutomatizmChain(pulseCount);
        return;
      }
      _activeChain.CurrentLinkId = linkId;

      // Получаем текущее звено
      var chain = _automatizmChainsSystem.GetChain(_activeChain.ChainId);
      var currentLink = chain?.Links.FirstOrDefault(l => l.ID == _activeChain.CurrentLinkId);

      if (currentLink == null)
      {
        StopCurrentAutomatizmChain(pulseCount);
        return;
      }

      // Получаем образ действий
      var actionsImage = _actionsImagesSystem.GetActionsImage(currentLink.ActionsImageId);
      if (actionsImage == null)
      {
        Logger.Warning($"Образ действий {currentLink.ActionsImageId} не найден");
        StopCurrentAutomatizmChain(pulseCount);
        return;
      }

      int phraseId = actionsImage.PhraseIdList?.FirstOrDefault() ?? 0;
      var actionIds = actionsImage.ActIdList?.ToList() ?? new List<int>();
      bool isVerbalOnly = !actionIds.Any() && phraseId > 0;

      // Звено CadOps-цепочки (ТЗ CadOps R10/R12): рецепт дельты без действий и фраз —
      // слайс описан в Params, мотор исполняет хост-среда по данным активного действия.
      bool isCadLink = CadOpsLinkContract.IsCadLinkParams(actionsImage.Params);

      if (!actionIds.Any() && phraseId <= 0 && !isCadLink)
      {
        Logger.Warning($"Образ действий {currentLink.ActionsImageId} не содержит ни действий, ни фразы");
        StopCurrentAutomatizmChain(pulseCount);
        return;
      }

      if (isCadLink && _adaptiveActionsSystem.DefaultAdaptiveActionId <= 0)
      {
        Logger.Warning($"Невозможно запустить звено CadOps {currentLink.ActionsImageId}: не задано действие-носитель по умолчанию");
        StopCurrentAutomatizmChain(pulseCount);
        return;
      }

      if (isVerbalOnly || isCadLink)
      {
        if (_adaptiveActionsSystem.DefaultAdaptiveActionId <= 0)
        {
          Logger.Warning($"Невозможно выполнить вербальное звено: не задано действие по умолчанию");
          StopCurrentAutomatizmChain(pulseCount);
          return;
        }
        actionIds.Add(_adaptiveActionsSystem.DefaultAdaptiveActionId);
      }

      var activationSource = isVerbalOnly ? ActionActivationSource.AutomatizmVerbalResponse : ActionActivationSource.Automatizm;
      int actionImageIdForToneMood = phraseId > 0 ? currentLink.ActionsImageId : 0;

      // Выполняем действия (для вербальной части передаём ID образа звена — для отображения тона и настроения)
      var result = ExecuteAdaptiveActions(
          actionIds,
          activationSource,
          0,
          phraseId,
          actionImageIdForToneMood,
          actionsImage.Params);

      if (!result.Success)
      {
        Logger.Warning($"Ошибка выполнения действий из образа {currentLink.ActionsImageId} в цепочке {_activeChain.ChainId}");
        StopCurrentAutomatizmChain(pulseCount);
        return;
      }

      // Логируем выполнение звена цепочки (используем первое действие из списка)
      int firstActionId = actionIds.First();
      _researchLogger?.LogChainLinkExecution(_activeChain.ChainId, _activeChain.CurrentLinkId, firstActionId, pulseCount);

      // Устанавливаем состояние ожидания оценки (оценка — по эффекту стимула оператора в период ожидания)
      _activeChain.IsWaitingForResult = true;
      _activeChain.LastStepPulse = pulseCount;
      _activeChain.StateAtWaitStart = (int)AppGlobalState.CurrentOverallState;

      // Режим исполнения CAD-звена (ТЗ CadOps R12/R15): вердикт приходит от хоста и может быть
      // позже окна отображения действия — таймаут не закрывает звено, пока вердикт не пришёл
      // (страховка — жёсткий предел пульсов, иначе звено зависло бы навсегда).
      _activeChain.IsCadExecution = isCadLink;

      if (isCadLink)
      {
        Logger.Info($"Звено {_activeChain.CurrentLinkId} цепочки {_activeChain.ChainId} — CadOps-слайс: " +
                    $"ожидание вердикта хоста (предел {CadExecutionHardLimitPulses} пульсов)");
        return;
      }

      Logger.Info($"Выполнено звено {_activeChain.CurrentLinkId} цепочки {_activeChain.ChainId}, " +
                  $"ожидание оценки в течение {_reflexActionDuration} пульсов");
    }

    /// <summary>
    /// Применяет эффект стимула оператора к активному звену цепочки и переходит к следующему звену (или завершает цепочку).
    /// Вызывается после применения воздействий с пульта в период ожидания. Оценка звена: -1, 0 или +1 по изменению состояния гомеостаза.
    /// </summary>
    public bool ApplyStimulusEffectAndAdvanceChain()
    {
      if (_activeChain == null || !_activeChain.IsWaitingForResult)
        return false;

      int chainId = _activeChain.ChainId;
      int stateNow = (int)AppGlobalState.CurrentOverallState;
      int stateBefore = _activeChain.StateAtWaitStart;
      int effect = stateNow > stateBefore ? 1 : (stateNow < stateBefore ? -1 : 0);

      _activeChain.LastEvaluation = effect;
      Logger.Info($"Оценка звена {_activeChain.CurrentLinkId} цепочки {chainId} по эффекту стимула: {effect} (состояние {stateBefore} → {stateNow})");

      _automatizmChainsSystem.UpdateLinkUsefulness(chainId, _activeChain.CurrentLinkId, effect);
      var nextStep = _automatizmChainsSystem.GetNextChainStepData(chainId, effect);

      int pulseCount = GlobalTimer.GlobalPulsCount;

      if (nextStep.ChainCompleted)
      {
        StopCurrentAutomatizmChain(pulseCount);
        return true;
      }

      _activeChain.CurrentLinkId = nextStep.NextLinkId;
      _activeChain.LastStepPulse = pulseCount;
      _activeChain.IsWaitingForResult = false;
      _activeChain.LastEvaluation = null;

      ExecuteChainLink(pulseCount);
      return true;
    }

    /// <summary>
    /// Устанавливает результат выполнения шага цепочки (используется только для цепочек рефлексов; для автоматизмов — ApplyStimulusEffectAndAdvanceChain).
    /// </summary>
    public bool SetChainStepResult(int chainId, int usefulness)
    {
      // Проверяем, что это текущая активная цепочка
      if (_activeChain == null || _activeChain.ChainId != chainId)
        return false;

      if (!_activeChain.IsWaitingForResult)
        return false;

      // Логируем только изменение оценки
      if (_activeChain.LastEvaluation != usefulness)
      {
        Logger.Info($"Оценка звена {_activeChain.CurrentLinkId} цепочки {chainId} изменена: " +
                   $"{_activeChain.LastEvaluation?.ToString() ?? "null"} -> {usefulness}");
      }

      _activeChain.LastEvaluation = usefulness;
      return true;
    }

    /// <summary>
    /// Применяет внешний вердикт мотора к звену активной цепочки <b>до истечения окна ожидания</b>
    /// (ТЗ CadOps R10/R12). Хост исполняет звено (CAD-реплей) и в момент завершения сравнивает
    /// отпечаток геометрии с эталоном лога: <c>ok</c> → +1, <c>fingerprint_mismatch</c> → −1.
    /// <para>
    /// Метод только ЗАПИСЫВАЕТ оценку в контекст цепочки: полезность звена применяет
    /// <see cref="ProcessAutomatizmChainsPulse"/> при закрытии окна. Запись до таймаута — ключевое
    /// требование: иначе стадийный дефолт (на стадии 2 это 0) подменил бы вердикт.
    /// </para>
    /// </summary>
    /// <param name="automatizmId">
    /// ID стартового автоматизма цепочки. 0 — применить к текущему звену без сверки ID.
    /// </param>
    /// <param name="assessment">Оценка звена: +1, −1 или 0 (знак нормализуется).</param>
    /// <returns><c>true</c>, если оценка записана в активное звено, ожидающее результат.</returns>
    public bool TryApplyChainAssessment(int automatizmId, int assessment)
    {
      if (_activeChain == null)
        return false;

      if (!_activeChain.IsWaitingForResult)
        return false;

      if (automatizmId > 0 && _activeChain.StartAutomatizmId != automatizmId)
      {
        Logger.Info(
            $"TryApplyChainAssessment: вердикт для автоматизма {automatizmId} отклонён " +
            $"(активная цепочка {_activeChain.ChainId} запущена автоматизмом {_activeChain.StartAutomatizmId})");
        return false;
      }

      int normalized = assessment > 0 ? 1 : (assessment < 0 ? -1 : 0);

      if (_activeChain.LastEvaluation != normalized)
      {
        Logger.Info(
            $"Оценка звена {_activeChain.CurrentLinkId} цепочки {_activeChain.ChainId} по вердикту мотора: " +
            $"{_activeChain.LastEvaluation?.ToString() ?? "null"} -> {normalized}");
      }

      _activeChain.LastEvaluation = normalized;

      // Вердикт получен — режим ожидания хоста снят, окно закроется штатно с этой оценкой
      // (стадийный дефолт уже недостижим: <see cref="OperatorEvaluated"/> = true).
      _activeChain.IsCadExecution = false;

      return true;
    }

    /// <summary>
    /// Останавливает выполнение цепочки
    /// </summary>
    private void StopCurrentAutomatizmChain(int pulseCount)
    {
      if (_activeChain == null)
        return;

      int chainId = _activeChain.ChainId;
      int completedLinksCount = _activeChain.CompletedActions.Count;
      bool? finalEvaluation = _activeChain.LastEvaluation.HasValue ? (bool?)(_activeChain.LastEvaluation.Value == 1) : null;
            
      // Логируем завершение цепочки ПЕРЕД её очисткой
      _researchLogger?.LogChainCompletion(chainId, pulseCount, completedLinksCount, finalEvaluation);
      
      _activeChain = null;
      _automatizmChainsSystem.StopChain(chainId);
      AppGlobalState.IsAutomatizmChainActive = false;

      Logger.Info($"Цепочка автоматизмов {chainId} остановлена");
    }

    /// <summary>
    /// Проверяет наличие активной цепочки
    /// </summary>
    public bool IsAutomatizmChainActive(int chainId = 0)
    {
      if (_activeChain == null)
        return false;

      if (chainId > 0)
        return _activeChain.ChainId == chainId;

      return true;
    }

    /// <summary>
    /// Получает ID активной цепочки
    /// </summary>
    public int GetActiveAutomatizmChainId()
    {
      return _activeChain?.ChainId ?? 0;
    }

    /// <summary>
    /// Получает текущее звено активной цепочки
    /// </summary>
    public int GetCurrentAutomatizmChainLink(int chainId)
    {
      if (_activeChain == null || _activeChain.ChainId != chainId)
        return 0;

      return _activeChain.CurrentLinkId;
    }

    /// <summary>
    /// Проверяет, ожидает ли цепочка результат выполнения
    /// </summary>
    public bool IsChainWaitingForResult(int chainId)
    {
      return _activeChain != null &&
             _activeChain.ChainId == chainId &&
             _activeChain.IsWaitingForResult;
    }

    #endregion

    #region Получение информации об автоматизмах

    /// <summary>
    /// Получает список действий для автоматизма
    /// </summary>
    public List<int> GetActionsForAutomatizm(Automatizm atmz)
    {
      try
      {
        if (!AreDependenciesSet || atmz == null)
          return new List<int>();

        ActionsImage actImg = null;
        actImg = _actionsImagesSystem.GetActionsImage(atmz.ActionsImageID);
        if (actImg == null)
          return new List<int>();

        return actImg.ActIdList ?? new List<int>();
      }
      catch
      {
        return new List<int>();
      }
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Освобождает ресурсы, используемые сервисом выполнения автоматизмов
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      _lock?.Dispose();
      _disposed = true;
      _instance = null;
    }

    #endregion
  }
}
