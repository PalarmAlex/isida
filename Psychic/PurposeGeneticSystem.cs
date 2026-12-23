﻿﻿﻿using ISIDA.Actions;
using ISIDA.Common;
using ISIDA.Psychic.Automatism;
using ISIDA.Reflexes;
using ISIDA.Sensors;
using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using static ISIDA.Actions.AdaptiveActionsSystem;
using static ISIDA.Psychic.Automatism.ActionsImagesSystem;

namespace ISIDA.Psychic
{
  /// <summary>
  /// Система управления гомеостатическими целями симбионта
  /// </summary>
  public sealed class PurposeGeneticImageSystem: IDisposable
  {
    private readonly InformationEnvironmentSystem _informationEnvironmentSystem;
    private readonly AutomatizmSystem _automatizmSystem;
    private readonly ActionsImagesSystem _actionsImagesSystem;
    private readonly AdaptiveActionsSystem _adaptiveActionsSystem;
    private InfluenceActionSystem _influenceActionSystem;
    private ConditionedReflexToAutomatizmConverter _conditionedReflexToAutomatizm;
    private AutomatizmChainsSystem _automatizmChainsSystem;
    private MirrorAutomatizmService _mirrorAutomatizmService;
    private VerbalBrocaImagesSystem _verbalBrocaImagesSystem;
    private SensorySystem _sensorySystem;
    private GeneticReflexesSystem _geneticReflexesSystem;
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private bool _disposed = false;
    private int oldAutomatizmId = 0;
    private IReadOnlyList<int> _stage2SearchPlayStyleIds = new List<int>();

    /// <summary>
    /// Хост-зависимый делегат для проверки наличия рецепта для G_AD.
    /// Устанавливается адаптером через SetRecipeChecker.
    /// Возвращает true, если для заданного actionId найден рецепт в каталоге.
    /// </summary>
    private Func<int, bool> _recipeChecker;

    /// <summary>
    /// Устанавливает хост-зависимый делегат для проверки наличия рецепта.
    /// </summary>
    /// <param name="checker">Функция проверки: actionId → true, если рецепт найден.</param>
    public void SetRecipeChecker(Func<int, bool> checker)
    {
      _recipeChecker = checker ?? throw new ArgumentNullException(nameof(checker));
    }

    #region Инициализация

    private static PurposeGeneticImageSystem _instance;

    /// <summary>
    /// Глобальный экземпляр системы. Должен быть инициализирован через InitializeInstance()
    /// </summary>
    public static PurposeGeneticImageSystem Instance => _instance ??
        throw new InvalidOperationException("PurposeGeneticSystem не инициализирован. Вызовите InitializeInstance().");

    /// <summary>
    /// Флаг инициализации класса
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Инициализирует глобальный экземпляр системы
    /// </summary>
    /// <exception cref="InvalidOperationException">Выбрасывается, если система уже была инициализирована ранее</exception>
    public static void InitializeInstance(
      InformationEnvironmentSystem informationEnvironmentSystem,
      ActionsImagesSystem actionsImagesSystem,
      AutomatizmSystem automatizmSystem,
      AdaptiveActionsSystem adaptiveActionsSystem)
    {
      if (_instance != null)
        throw new InvalidOperationException("PurposeGeneticSystem уже инициализирован.");

      _instance = new PurposeGeneticImageSystem(
        informationEnvironmentSystem, 
        actionsImagesSystem, 
        automatizmSystem, 
        adaptiveActionsSystem);
    }

    private PurposeGeneticImageSystem(
      InformationEnvironmentSystem informationEnvironmentSystem,
      ActionsImagesSystem actionsImagesSystem,
      AutomatizmSystem automatizmSystem,
      AdaptiveActionsSystem adaptiveActionsSystem)
    {
      try
      {
        _informationEnvironmentSystem = informationEnvironmentSystem ?? throw new ArgumentNullException(nameof(informationEnvironmentSystem));
        _actionsImagesSystem = actionsImagesSystem ?? throw new ArgumentNullException(nameof(actionsImagesSystem));
        _automatizmSystem = automatizmSystem ?? throw new ArgumentNullException(nameof(automatizmSystem));
        _adaptiveActionsSystem = adaptiveActionsSystem ?? throw new ArgumentNullException(nameof(adaptiveActionsSystem));
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    /// <summary>
    /// Вторичная инициализация
    /// </summary>
    public void SetDopPurposeGeneticImageSystem(
      ConditionedReflexToAutomatizmConverter conditionedReflexToAutomatizm,
      AutomatizmChainsSystem automatizmChainsSystem)
    {
      _conditionedReflexToAutomatizm = conditionedReflexToAutomatizm ?? throw new ArgumentNullException(nameof(conditionedReflexToAutomatizm));
      _automatizmChainsSystem = automatizmChainsSystem ?? throw new ArgumentNullException(nameof(automatizmChainsSystem));
    }

    /// <summary>
    /// Зависимости для создания эхо-автоматизмов с цепочкой на 2-й стадии (при отсутствии автоматизма и !VeryActual).
    /// </summary>
    public void SetStage2EchoDependencies(
      MirrorAutomatizmService mirrorAutomatizmService,
      VerbalBrocaImagesSystem verbalBrocaImagesSystem,
      SensorySystem sensorySystem)
    {
      _mirrorAutomatizmService = mirrorAutomatizmService;
      _verbalBrocaImagesSystem = verbalBrocaImagesSystem;
      _sensorySystem = sensorySystem;
    }

    /// <summary>
    /// Устанавливает InfluenceActionSystem для проверки активных probe-EA.
    /// </summary>
    public void SetInfluenceActionSystem(InfluenceActionSystem influenceActionSystem)
    {
      _influenceActionSystem = influenceActionSystem ?? throw new ArgumentNullException(nameof(influenceActionSystem));
    }

    /// <summary>
    /// Устанавливает GeneticReflexesSystem для проверки наличия триггера Level3 (EA/Command)
    /// у безусловного рефлекса перед селективным клонированием (путь A).
    /// </summary>
    /// <param name="geneticReflexesSystem">Система безусловных рефлексов.</param>
    public void SetGeneticReflexesSystem(GeneticReflexesSystem geneticReflexesSystem)
    {
      _geneticReflexesSystem = geneticReflexesSystem ?? throw new ArgumentNullException(nameof(geneticReflexesSystem));
    }

    /// <summary>
    /// Задаёт список кодов стилей Поиск/Игра для механизма 3 стадии 2 (случайная проба).
    /// Передаётся адаптером из настроек через <see cref="ISIDA.Common.IsidaConfig.Stage2SearchPlayStyleIds"/>.
    /// Пустой список означает, что проверка стилей не ограничивается.
    /// </summary>
    /// <param name="styleIds">Список ID стилей (например, 3,5,7).</param>
    public void SetStage2SearchPlayStyleIds(IReadOnlyList<int> styleIds)
    {
      _stage2SearchPlayStyleIds = styleIds ?? new List<int>();
      //Logger.Info(
      //    "SetStage2SearchPlayStyleIds: " +
      //    (string.Join(",", _stage2SearchPlayStyleIds) ?? string.Empty));
    }

    /// <summary>
    /// Парсит строку кодов стилей через запятую и задаёт список.
    /// </summary>
    /// <param name="commaSeparatedIds">Строка вида "3,5,7" или пустая строка.</param>
    public void SetStage2SearchPlayStyleIds(string commaSeparatedIds)
    {
      var ids = (commaSeparatedIds ?? string.Empty)
          .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
          .Select(s =>
          {
            int id;
            return int.TryParse(s.Trim(), out id) ? id : 0;
          })
          .Where(id => id > 0)
          .ToList();
      SetStage2SearchPlayStyleIds((IReadOnlyList<int>)ids);
    }

    #endregion

    #region Константы и структуры

    /// <summary>
    /// Образ гомеостатической целм
    /// </summary>
    public class PurposeGeneticImage
    {
      /// <summary>
      /// Номер пульса
      /// </summary>
      public int Puls { get; set; }

      /// <summary>
      /// Флаг актуальности цели (True - очень актуальна)
      /// </summary>
      public bool VeryActual { get; set; }

      /// <summary>
      /// ID параметра гомеостаза как цели для улучшения в данных условиях - текущий приоритет по функции потребности
      /// </summary>
      public int TargetId { get; set; }

      /// <summary>
      /// Выбранный образ действия для данной цели
      /// </summary>
      public ActionsImage ActionImage { get; set; }
    }

    #endregion

    #region Статические поля

    /// <summary>
    /// Объекты PurposeGeneticObject накапливаются в оперативке и удаляются во сне
    /// </summary>
    private static List<PurposeGeneticImage> PurposeGeneticObject = new List<PurposeGeneticImage>();

    /// <summary>
    /// Текущая цель сохраняется до перекрытия следующим orientation_N()
    /// </summary>
    private static PurposeGeneticImage CurrentPurposeGenetic { get; set; }

    /// <summary>
    /// Предыдущая цель
    /// </summary>
    private static PurposeGeneticImage OldPurposeGenetic { get; set; }

    #endregion

    #region Управление образами целей

    /// <summary>
    /// Получить текущий гомеостатический образ
    /// </summary>
    public PurposeGeneticImage GetPurposeGeneticImage()
    {
      _lock.EnterReadLock();
      try
      {
        var purposeGenetic = new PurposeGeneticImage
        {
          Puls = GlobalTimer.GlobalPulsCount,
          VeryActual = _informationEnvironmentSystem.VeryActualSituation,
          TargetId = AppGlobalState.DominantParam
        };

        var actionIdList = GetActiveAdaptiveActionsOfReflexes();
        ActionsImage actionImage = null;
        if (actionIdList.Count == 0)
          actionIdList = new List<int> { AppGlobalState.DefaultAdaptiveActionId };

        (_, actionImage) = _actionsImagesSystem.CreateNewActionsImageWithIdNoLock(0, 0, actionIdList, null, 0, 0, true);
        purposeGenetic.ActionImage = actionImage;

        PurposeGeneticObject.Add(purposeGenetic);
        OldPurposeGenetic = CurrentPurposeGenetic;
        CurrentPurposeGenetic = purposeGenetic;

        return purposeGenetic;
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        return null;
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает список активных моторных действий
    /// </summary>
    public List<int> GetActiveAdaptiveActionsOfReflexes()
    {
      // Моторы сработавших рефлексов читаются на любой стадии (не только < 3): на стадии 3
      // селективный клон (путь A) обязан получить мотор условного/безусловного, иначе вместо него
      // в цель попадает DefaultAdaptiveActionId (в Velum — G_AD без рецепта). Если рефлексов на этом
      // пульсе нет — списки пусты (сброс в ResetStates), возвращается пусто и вызывающий код
      // подставляет дефолт, как и раньше.
      var conditionActionsIdArr = (List<int>)AppGlobalState.ConditionedReflexesActions;
      if (conditionActionsIdArr != null && conditionActionsIdArr.Count > 0)
        return conditionActionsIdArr;
      else
      {
        var geneticActionsIdArr = (List<int>)AppGlobalState.GeneticReflexesActions;
        if (geneticActionsIdArr != null && geneticActionsIdArr.Count > 0)
          return geneticActionsIdArr;
      }

      return new List<int>();
    }

    /// <summary>
    /// Получить автоматизм по гомеостатической цели.
    /// Путь A (селективный клон): при опасной ситуации (VeryActual), рвущемся на выполнение
    /// безусловном рефлексе (CurrentGeneticReflexID &gt; 0) либо признаке условного (FlgConditionReflexes)
    /// — создаётся автоматизм по генетической цели. Иначе на 2-й стадии: зеркало по моторной части (M),
    /// эхо по вербальному стимулу (B) либо случайная проба.
    /// </summary>
    public Automatizm GetAutomatizmByGeneticPurpose()
    {
      try
      {
        var purposeGenetic = GetPurposeGeneticImage();
        if (purposeGenetic == null)
        {
          // Причина уже в логе (Logger.Error внутри GetPurposeGeneticImage) — здесь только факт пропуска.
          Logger.Info("GetAutomatizmByGeneticPurpose: не получен образ цели — выбор автоматизма пропущен");
          return null;
        }

        Automatizm atmz = null;

        // Селективный клон (путь A) — только на стадии 2.
        // Поводов три и они разнородны: опасная ситуация, рвущийся на выполнение безусловный
        // рефлекс либо признак условного. Сам факт повода закрывает остальные пути (приоритет A),
        // даже если клон в итоге не создан (например, у G_AD нет рецепта).
        // Повод по безусловному рефлексу признаётся только если у него есть триггер Level3
        // (EA/Command): рефлекс, отобранный лишь по состоянию (Level1) и стилям (Level2), без
        // пускового стимула клонировать нельзя — это мусорные автоматизмы. У условного Level3
        // есть по построению (это его пусковой образ), поэтому признак условного не проверяется.
        bool hasGeneticTrigger = AppGlobalState.CurrentGeneticReflexID > 0 && FiredGeneticReflexHasLevel3();
        if (AppGlobalState.CurrentGeneticReflexID > 0 && !hasGeneticTrigger)
          Logger.Info(
              "GetAutomatizmByGeneticPurpose: б/у рефлекс ID=" + AppGlobalState.CurrentGeneticReflexID +
              " без триггера Level3 (EA/Command) — не является поводом для селективного клона");
        bool hasConditionedTrigger = AppGlobalState.FlgConditionReflexes;
        bool hasCloneTrigger = purposeGenetic.VeryActual || hasGeneticTrigger || hasConditionedTrigger;

        if (hasCloneTrigger && AppGlobalState.EvolutionStage == 2)
        {
          if (purposeGenetic.ActionImage != null)
          {
            atmz = CreateAutomatizmByGeneticPurpose(purposeGenetic);
            if (atmz != null) ShortLogChannel.Write("Селективный клон", "; ");
          }
          return atmz;
        }

        // Остальные пути существуют только на 2-й стадии. !VeryActual здесь гарантирован:
        // при VeryActual выше уже сработал бы путь A, поэтому повторять эту проверку
        // в каждой ветке не нужно.
        if (AppGlobalState.EvolutionStage != 2)
          return null;

        // Путь M: зеркальный автоматизм по моторной части стимула с пульта.
        // Когда стимул содержит InfluenceAction, но рефлекса на него нет — мотор берётся
        // из справочника AdaptiveActions по полю InfluenceActionId. Цепочка НЕ переносится:
        // она нарастает обучением. Не конфликтует с путём B, так как проверяет наличие
        // моторной части стимула (IsOperatorActionRepeatStimulus).
        // На 2-й стадии зеркаление без привязки к TeachingMode (как на 3-й стадии).
        if (_mirrorAutomatizmService != null && IsOperatorActionRepeatStimulus())
        {
          int nodeId = AppGlobalState.AutomatizmNodeId;
          int stimulusImageId = AppGlobalState.CurrentStimulusActionsImageId;
          if (nodeId > 0 && stimulusImageId > 0)
          {
            int mirrorId = _mirrorAutomatizmService.TryCreateMirrorFromInfluenceActions(nodeId, stimulusImageId);
            if (mirrorId > 0)
            {
              atmz = _automatizmSystem.GetAutomatizmById(mirrorId);
              if (atmz != null) ShortLogChannel.Write("Зеркальный автоматизм", "; ");
            }
            else
              Logger.Info("PurposeGeneticSystem: путь M — нет связи InfluenceActionId в AdaptiveActions");
          }
        }
        // Путь M-команда: зеркальный автоматизм по командному стимулу (CommandPatternId).
        // Запускается, когда нет моторной части (InfluenceActionId), но есть командная часть
        // (CommandPatternIdList) в текущем образе стимула. Приоритет InfluenceActionId над
        // CommandPatternId обеспечивается else-if структурой.
        else if (_mirrorAutomatizmService != null && HasCurrentCommandStimulus())
        {
          int nodeId = AppGlobalState.AutomatizmNodeId;
          int stimulusImageId = AppGlobalState.CurrentStimulusActionsImageId;
          if (nodeId > 0 && stimulusImageId > 0)
          {
            int mirrorId = _mirrorAutomatizmService.TryCreateMirrorFromCommandPattern(nodeId, stimulusImageId);
            if (mirrorId > 0)
            {
              atmz = _automatizmSystem.GetAutomatizmById(mirrorId);
              if (atmz != null) ShortLogChannel.Write("Зеркальный автоматизм (команда)", "; ");
            }
            else
              Logger.Info("PurposeGeneticSystem: путь M-команда — нет связи CommandPatternId в AdaptiveActions");
          }
        }
        // Путь B-CAD: эхо-автоматизм по вербальному стимулу, где мотором служит CAD-рецепт текущего
        // шага построения (последний самодостаточный сегмент, ещё не ставший CadOps-образом).
        // Триггер — вербальный узел фразы, мотор — образ рецепта с Params. Стоит перед обычным путём B:
        // если рецепта нет или эхо с ним уже есть (дедуп по паре узел+образ), откатываемся к пути B.
        else if (AppGlobalState.CurActiveVerbalId != 0 &&
                 _influenceActionSystem != null &&
                 _influenceActionSystem.LastAppliedCadStepRecipeImageId > 0)
        {
          atmz = TryCreateStage2CadEcho();
          if (atmz != null)
            ShortLogChannel.Write("Эхо-CAD Автоматизм", "; ");
          else
          {
            atmz = TryCreateStage2EchoWithChainFromStimulusContext();
            if (atmz != null) ShortLogChannel.Write("Эхо - Автоматизм", "; ");
          }
        }
        else if (AppGlobalState.CurActiveVerbalId != 0 &&
                 _mirrorAutomatizmService != null &&
                 _verbalBrocaImagesSystem != null &&
                 _sensorySystem?.VerbalChannel != null)
        {
          // Path B: эхо-автоматизм по вербальному стимулу (без моторной части).
          // Моторная часть стимула обрабатывается выше, в пути M.
          // На 2-й стадии зеркаление без привязки к TeachingMode (как на 3-й стадии).
          atmz = TryCreateStage2EchoWithChainFromStimulusContext();
          if (atmz != null) ShortLogChannel.Write("Эхо - Автоматизм", "; ");
        }
        else
        {
          // Механизм 3 — случайная проба: Search/Play стили активны, нет usable atmz
          atmz = TryCreateRandomProbeAutomatizm(purposeGenetic);
          if (atmz != null) ShortLogChannel.Write("Случайный Автоматизм", "; ");
        }

        return atmz;
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        return null;
      }
    }

    /// <summary>
    /// Проверяет, есть ли у текущего сработавшего безусловного рефлекса триггер Level3
    /// (внешние воздействия EA либо паттерны Command-канала). Рефлекс, отобранный только по
    /// состоянию (Level1) и стилям (Level2), без пускового стимула не имеет и не должен
    /// клонироваться в автоматизм. Если ссылка на систему рефлексов не задана или рефлекс
    /// не найден — считаем Level3 отсутствующим (консервативно, чтобы не плодить мусор).
    /// </summary>
    /// <returns>true, если у сработавшего б/у рефлекса есть хотя бы один EA или Command-паттерн.</returns>
    private bool FiredGeneticReflexHasLevel3()
    {
      if (_geneticReflexesSystem == null)
        return false;

      var reflex = _geneticReflexesSystem.GetGeneticReflex(AppGlobalState.CurrentGeneticReflexID);
      if (reflex == null)
        return false;

      bool hasInfluence = reflex.InfluenceActionIds != null && reflex.InfluenceActionIds.Count > 0;
      bool hasCommand = reflex.CommandPatternIds != null && reflex.CommandPatternIds.Count > 0;
      return hasInfluence || hasCommand;
    }

    /// <summary>
    /// Путь B-CAD (стадия 2): эхо-автоматизм, где триггером служит вербальный узел фразы, а мотором —
    /// CAD-рецепт последнего самодостаточного сегмента построения (<see cref="InfluenceActionSystem.LastAppliedCadStepRecipeImageId"/>).
    /// </summary>
    /// <remarks>
    /// Цепочки на стадии 2 нет: одно звено = один рецепт. Цепочка нарастает на стадии 3 в
    /// <see cref="MirrorAutomatizmService"/>, а автоматизм, созданный здесь, служит её якорем.
    /// Дедуп «чего ещё нет как CAD-образа» не отдельной проверкой: <c>checkUnicum: true</c> внутри
    /// <see cref="AutomatizmSystem.CreateNewAutomatizm(int, int, bool, AutomatizmConsolidationService.AutomatizmCreationRole)"/>
    /// отсекает повторное эхо на том же узле с тем же рецептом.
    /// </remarks>
    /// <returns>Созданный эхо-автоматизм или null (нет рецепта, узла или эхо уже существует).</returns>
    private Automatizm TryCreateStage2CadEcho()
    {
      int nodeId = AppGlobalState.AutomatizmNodeId;
      int recipeImageId = _influenceActionSystem.LastAppliedCadStepRecipeImageId;

      if (nodeId <= 0 || recipeImageId <= 0)
        return null;

      int echoId = _mirrorAutomatizmService != null
          ? _mirrorAutomatizmService.TryCreateStage2CadEcho(nodeId, recipeImageId)
          : 0;

      if (echoId <= 0)
      {
        Logger.Info($"Путь B-CAD: эхо не создано (узел={nodeId}, рецепт={recipeImageId}) — откат к вербальному эхо");
        return null;
      }

      return _automatizmSystem.GetAutomatizmById(echoId);
    }

    /// <summary>
    /// Создаёт эхо-автоматизм с цепочкой на 2-й стадии по контексту стимула с пульта (AppGlobalState + CurActiveVerbalId).
    /// </summary>
    private Automatizm TryCreateStage2EchoWithChainFromStimulusContext()
    {
      int nodeId = AppGlobalState.AutomatizmNodeId;
      int actionsImageId = AppGlobalState.CurrentStimulusActionsImageId;
      var actionIdList = AppGlobalState.CurrentStimulusActionIdList ?? new List<int>();
      int toneId = AppGlobalState.CurrentStimulusToneId;
      int moodId = AppGlobalState.CurrentStimulusMoodId;

      if (nodeId <= 0 || actionsImageId <= 0)
        return null;

      var verbalImage = _verbalBrocaImagesSystem.GetVerbalBrocaImage(AppGlobalState.CurActiveVerbalId);
      var phraseIdList = verbalImage?.PhraseIdList;
      if (phraseIdList == null || phraseIdList.Count == 0)
        return null;

      // Для одной фразы с дефисом («кора-мора») включаем авторитарный режим, чтобы части добавились в канал и нашлись для цепочки
      var verbal = _sensorySystem?.VerbalChannel;
      bool wasAuthoritative = verbal?.AuthoritativeMode ?? false;
      if (verbal != null && phraseIdList.Count == 1)
        verbal.AuthoritativeMode = true;
      try
      {
        List<int> parts = phraseIdList.Count == 1
            ? _sensorySystem.VerbalChannel.GetPartPhraseIdsFromPhraseId(phraseIdList[0])
            : phraseIdList.ToList();
        if (parts == null || parts.Count == 0)
          return null;

        int echoId = _mirrorAutomatizmService.TryCreateStage2EchoWithChain(
            nodeId,
            actionsImageId,
            parts,
            actionIdList,
            toneId,
            moodId);
        if (echoId <= 0)
          return null;

        return _automatizmSystem.GetAutomatizmById(echoId);
      }
      finally
      {
        if (verbal != null && phraseIdList.Count == 1)
          verbal.AuthoritativeMode = wasAuthoritative;
      }
    }

    /// <summary>
    /// Механизм 3 — случайная проба на стадии 2.
    /// Когда: EvolutionStage == 2, !VeryActual, активны стили Поиск/Игра, нет usable atmz.
    /// Как: один случайный релевантный G_AD -> create-one atmz тем же путём, что genetic purpose.
    /// Не использовать RandomBranchAutomatizmStrategy (infoFunc_30) — это ст. 4+.
    /// Приоритет: ожидание оператора (сессия наблюдения) > пауза > случайная проба.
    /// </summary>
    private static readonly Random _random = new Random();

    private Automatizm TryCreateRandomProbeAutomatizm(PurposeGeneticImage purposeGenetic)
    {
      try
      {
        // Эволюция и VeryActual уже проверены в вызывающем методе, но оставляем для безопасности.
        if (AppGlobalState.EvolutionStage != 2)
          return null;

        if (purposeGenetic.VeryActual)
          return null;

        // Пауза перед случайной пробой: ждём, пока истечёт WaitingPeriodForActionsVal.
        // Это время ожидания ответа оператора — по сути пауза перед своими случайными действиями.
        int waitPeriod = AppGlobalState.WaitingPeriodForActionsVal;
        if (waitPeriod > 0 && GlobalTimer.GlobalPulsCount < waitPeriod)
        {
          Logger.Info($"TryCreateRandomProbeAutomatizm: pause active (waitPeriod={waitPeriod}, pulse={GlobalTimer.GlobalPulsCount}) — skipping random probe");
          return null;
        }

        // Проверяем, активны ли стили Поиск и/или Игра
        // Стили хранятся в AppGlobalState — проверяем через текущее настроение/эмоции
        bool hasSearchOrPlayStyle = CheckSearchOrPlayStyle();
        if (!hasSearchOrPlayStyle)
          return null;

        // Находим кандидаты G_AD под целевой параметр
        int targetParamId = purposeGenetic.TargetId;
        if (targetParamId <= 0)
          targetParamId = AppGlobalState.DominantParam;

        if (targetParamId <= 0)
          return null;

        var allActions = _adaptiveActionsSystem.GetAllAdaptiveActions();
        var candidates = allActions
            .Where(a => a.TargetGomeoParamIdArr != null && a.TargetGomeoParamIdArr.Contains(targetParamId))
            .ToList();

        if (candidates.Count == 0)
          return null;

        // Выбираем один случайный G_AD
        var selectedAction = candidates[_random.Next(candidates.Count)];
        int selectedActionId = selectedAction.Id;

        Logger.Info(
            $"TryCreateRandomProbeAutomatizm: selected actionId={selectedActionId} " +
            $"targetParam={targetParamId} candidates={candidates.Count}");

        // Создаём ActionsImage с одним G_AD
        int actionsImageId;
        (actionsImageId, _) = _actionsImagesSystem.CreateNewActionsImageWithIdNoLock(
            0, 0, new List<int> { selectedActionId }, null, 0, 0, true);

        if (actionsImageId <= 0)
          return null;

        // Создаём автоматизм на текущем узле дерева
        int branchId = AppGlobalState.AutomatizmNodeId;
        int atmzId;
        Automatizm atmz = null;
        (atmzId, atmz) = _automatizmSystem.CreateNewAutomatizm(branchId, actionsImageId);

        if (atmz == null)
          return null;

        // Начальная Usefulness = 0 (нейтрально, будет оценена после исполнения)
        atmz.Usefulness = 0;

        Logger.Info(
            $"TryCreateRandomProbeAutomatizm: created atmzId={atmzId} " +
            $"branchId={branchId} actionsImageId={actionsImageId} usefulness=0");

        return atmz;
      }
      catch (Exception ex)
      {
        Logger.Error($"TryCreateRandomProbeAutomatizm: {ex.Message}");
        return null;
      }
    }

    /// <summary>
    /// Проверяет, активны ли стили Поиск и/или Игра.
    /// Использует список кодов стилей, заданный через
    /// <see cref="SetStage2SearchPlayStyleIds(IReadOnlyList{int})"/>.
    /// Если список пуст — проверка стилей не ограничивается.
    /// </summary>
    private bool CheckSearchOrPlayStyle()
    {
      try
      {
        // Список стилей передаётся адаптером через IsidaConfig.Stage2SearchPlayStyleIds
        if (_stage2SearchPlayStyleIds != null && _stage2SearchPlayStyleIds.Count > 0)
        {
          // Проверяем, есть ли активные стили из списка
          var currentStyles = AppGlobalState.ActiveStyles;
          if (currentStyles != null)
          {
            bool hasMatchingStyle = currentStyles.Any(s => s != null && _stage2SearchPlayStyleIds.Contains(s.Id));
            if (hasMatchingStyle)
            {
              Logger.Info($"CheckSearchOrPlayStyle: active search/play style found (ids={string.Join(",", _stage2SearchPlayStyleIds)})");
              return true;
            }
          }
        }
        else
        {
          // Список пуст — не ограничиваем (разрешены все стили)
          return true;
        }

        // Fallback: если OverallState не Bad и нет вербального стимула — стили Search/Play могут быть активны
        bool overallNotBad = AppGlobalState.CurrentOverallState != AppGlobalState.HomeostasisState.Bad;
        bool hasVerbalStimulus = AppGlobalState.CurActiveVerbalId > 0;
        bool fallback = overallNotBad && !hasVerbalStimulus;

        Logger.Info($"CheckSearchOrPlayStyle: fallback result={fallback} overallNotBad={overallNotBad} hasVerbalStimulus={hasVerbalStimulus}");
        return fallback;
      }
      catch
      {
        return false;
      }
    }

    /// <summary>
    /// Признак того, что текущий стимул с пульта — повтор действия оператора (а не чистая фраза).
    /// Используется гейтом пути B на 2-й стадии: чистую вербальную фразу эхокаем, стимул
    /// с моторной частью — нет.
    /// <para>
    /// Исторически гейт проверял статичный <c>IsActive</c> probe-EA метрик среды
    /// (<see cref="InfluenceActionSystem"/>), но в AIStudio/Velum метрики активны постоянно
    /// как каналы восприятия → гейт был истинен всегда и легитимное вербальное эхо не создавалось.
    /// Корректный признак — моторная часть именно текущего стимула
    /// (<see cref="AppGlobalState.CurrentStimulusActionIdList"/>), заполняемая в PsychicSystem.
    /// </para>
    /// </summary>
    internal static bool IsOperatorActionRepeatStimulus()
    {
      var motorPart = AppGlobalState.CurrentStimulusActionIdList;
      return motorPart != null && motorPart.Count > 0;
    }

    /// <summary>
    /// Признак того, что текущий стимул с пульта содержит командную часть (Command-канал).
    /// Используется гейтом командного зеркалирования на 2-й стадии: если в текущем образе
    /// действий есть непустой <see cref="ActionsImagesSystem.ActionsImage.CommandPatternIdList"/>.
    /// </summary>
    internal bool HasCurrentCommandStimulus()
    {
      if (_actionsImagesSystem == null)
        return false;
      int imageId = AppGlobalState.CurrentStimulusActionsImageId;
      if (imageId <= 0)
        return false;
      var img = _actionsImagesSystem.GetActionsImage(imageId);
      return img != null && img.CommandPatternIdList != null && img.CommandPatternIdList.Count > 0;
    }

    /// <summary>
    /// Обработка автоматизма, рвущегося на выполнение - простейший вариант
    /// </summary>
    public Automatizm GetBasicAutomatizmByPurpose(int atmtzmID)
    {
      try
      {
        var atmz = _automatizmSystem.GetAutomatizmById(atmtzmID);
        if(atmz == null)
        {
          Logger.Info($"Нет автоматизма ID={atmtzmID}");
          return null;
        }

        var purposeGenetic = GetPurposeGeneticImage();
        if (purposeGenetic == null)
        {
          Logger.Info($"Нет гомеостатической цели для проверки автоматизма ID={atmtzmID}");
          return null;
        }

        ActionsImage actImg = null;
        actImg = _actionsImagesSystem.GetActionsImage(atmz.ActionsImageID);
        if (actImg == null)
        {
          // Автоматизм пережил пересоздание данных образов действий (automatizm.dat и
          // action_images.dat могут разойтись после сброса стадий): запускать нечего.
          Logger.Info($"Нет образа действий ID={atmz.ActionsImageID} для автоматизма ID={atmtzmID} — проверка отменена");
          return null;
        }

        bool IsHasThreat = HasThreat(actImg.ToneId, actImg.MoodId);

        // значимая новизна: не полное распознавание + опасные признаки в Tone и/или Mood
        if (IsHasThreat && AppGlobalState.CurrentFindAtmzStepCount == 3)
          return atmz;

        // опасная ситуация
        if (purposeGenetic.VeryActual)
        {
          if (oldAutomatizmId == atmz.ID)
            return null;  // чтобы не долбить одно и тоже постоянно     
          else
            oldAutomatizmId = atmz.ID;
        }
        else
        {
          // если автоматизм протух, и состояние симбионта Bad, создаем новый на базе гомеостатических целей
          if(atmz.Usefulness < 0)
          {
            if(AppGlobalState.CurrentOverallState == AppGlobalState.HomeostasisState.Bad)
            {
              int dominantParamId = AppGlobalState.DominantParam;
              var activeActions = _adaptiveActionsSystem.GetActiveAdaptiveActionsList();
              var actionsForDominantParam = activeActions
                  .Where(action => action.TargetGomeoParamIdArr != null &&
                                   action.TargetGomeoParamIdArr.Contains(dominantParamId))
                  .ToList();

              // Выбираем 1 действие с максимальным Vigor
              AdaptiveAction bestAction = null;
              var actionIdList = new List<int>();
              if (actionsForDominantParam.Count > 0)
              {
                bestAction = actionsForDominantParam
                    .OrderByDescending(a => a.Vigor)
                    .FirstOrDefault();

                actionIdList = new List<int> { bestAction.Id };
              }
              else
                actionIdList = new List<int> { AppGlobalState.DefaultAdaptiveActionId };

              ActionsImage actionImage = null;
              (_, actionImage) = _actionsImagesSystem.CreateNewActionsImageWithIdNoLock(0, 0, actionIdList, null, 0, 0, true);
              purposeGenetic.ActionImage = actionImage;
              atmz = CreateAutomatizmByGeneticPurpose(purposeGenetic);
            }
          }
        }
        return atmz;
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        return null;
      }     
    }

    /// <summary>
    /// Создать и запустить автоматизм по гомеостатической цели
    /// </summary>
    public Automatizm CreateAutomatizmByGeneticPurpose(PurposeGeneticImage purposeGenetic)
    {
      if(purposeGenetic == null || purposeGenetic.ActionImage == null)
        return null;

      try
      {
        // Проверка: текущий триггер с пульта не является явным учительским воздействием.
        // Если кнопка «поощрить/наказать» настроена (>0) и текущий мотор совпадает —
        // автоматизм не создаём.
        if (AppGlobalState.CurrentStimulusActionIdList != null)
        {
          foreach (int actionId in AppGlobalState.CurrentStimulusActionIdList)
          {
            if (AppGlobalState.IsTeacherInfluenceId(actionId))
            {
              Logger.Info($"Пропущен клон (учительское воздействие): actionId={actionId}, образ={purposeGenetic.ActionImage.Id}");
              return null;
            }
          }
        }

        // Проверка: G_AD должен иметь recipe slots (настраиваемые параметры).
        // Если для G_AD нет рецепта — не клонируем, так как это без адаптивной ценности.
        var aArr = purposeGenetic.ActionImage.ActIdList;
        if (aArr != null && aArr.Count > 0)
        {
          bool hasRecipe = false;
          foreach (int actId in aArr)
          {
            var action = _adaptiveActionsSystem.GetAdaptiveAction(actId);
            if (action != null)
            {
              // Если хост установил делегат проверки рецепта — используем его.
              if (_recipeChecker != null)
              {
                if (_recipeChecker(actId))
                {
                  hasRecipe = true;
                  break;
                }
              }
              else
              {
                // Fallback: упрощённая проверка через TargetGomeoParamIdArr.
                if (action.TargetGomeoParamIdArr != null && action.TargetGomeoParamIdArr.Count > 0)
                {
                  hasRecipe = true;
                  break;
                }
              }
            }
          }

          if (!hasRecipe)
          {
            Logger.Info($"Skipping clone: no recipe slots for action image Id={purposeGenetic.ActionImage.Id}");
            return null;
          }
        }

        int branchID = AppGlobalState.AutomatizmNodeId;
        var sArr = purposeGenetic.ActionImage.PhraseIdList;
        int toneId = purposeGenetic.ActionImage.ToneId;
        int moodId = purposeGenetic.ActionImage.MoodId;

        // На стадии 2 при действиях от безусловного рефлекса клонируем цепочку, если есть
        // (цепочка — улучшение клона; без поднятого конвертера клон создаётся без неё).
        int automatizmChainId = 0;
        if (AppGlobalState.EvolutionStage == 2 && AppGlobalState.CurrentGeneticReflexID > 0
            && _conditionedReflexToAutomatizm != null)
        {
          var chainResult = _conditionedReflexToAutomatizm.CreateAutomatizmChainFromGeneticReflex(
              AppGlobalState.CurrentGeneticReflexID, branchID);
          if (chainResult.Success && chainResult.ChainId > 0)
            automatizmChainId = chainResult.ChainId;
        }

        int actionImageId = 0;
        (actionImageId, _) = _actionsImagesSystem.CreateNewActionsImageWithIdNoLock(0, 0, aArr, sArr, toneId, moodId, true);
        Automatizm atmz = null;
        (_, atmz) = _automatizmSystem.CreateNewAutomatizm(branchID, actionImageId);

        if (atmz != null && automatizmChainId > 0)
        {
          atmz.NextID = automatizmChainId;
          var chain = _automatizmChainsSystem.GetChain(automatizmChainId);
          if (chain != null)
            chain.StartAutomatizmId = atmz.ID;
        }

        return atmz;
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        return null;
      }
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Освобождает ресурсы, используемые объектом
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      try
      {
        _lock?.Dispose();
        _disposed = true;
        _instance = null;
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
      }
    }

    #endregion

  }
}
