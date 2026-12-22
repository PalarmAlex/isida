using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ISIDA.Actions;
using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using ISIDA.Reflexes;
using ISIDA.Sensors;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Тесты живого сдвига стадии 3 (PLAN-4 D22): обёртка
  /// <see cref="AutomatizmSystem.CreateShiftAutomatizmWithContext"/> и её вызов из реального
  /// пути CAD-стимула — <see cref="InfluenceActionSystem.ApplyMultipleInfluenceActions"/> с
  /// <c>prevCadOpImageId</c> (предыдущий CadOps-образ) и <c>cadStepRecipeImageId</c>
  /// (рецепт текущего шага).
  /// </summary>
  /// <remarks>
  /// Сдвиг «контекст prev-образа → рецепт текущего шага» создаётся строго после активации
  /// и только на стадии 3: стадия 2 — только образы (D21), 4+ — другой контур
  /// (<c>TryCreateTeachingShiftAutomatizm</c>). Автомatism-подсистемы поднимаются идемпотентно
  /// по образцу <see cref="CadStimulusActivationPathTests"/>.
  /// </remarks>
  [Collection("EngineIntegration")]
  public sealed class CadLiveShiftTests : EngineIntegrationTestBase
  {
    public CadLiveShiftTests(EngineFixture engine) : base(engine)
    {
      EnsureChainSystems();
      ReflexesActivator.Instance.SetPsychicSystemm(PsychicSystem.Instance);

      // Зависимости живого сдвига (в IsidaEngine это шаг 24a): дерево + образы восприятия.
      AutomatizmSystem.InitializeWithCadShift(AutomatizmTreeSystem.Instance, PerceptionImagesSystem.Instance);
    }

    private static AutomatizmTreeSystem AutomatizmTree => AutomatizmTreeSystem.Instance;

    /// <summary>
    /// Идемпотентно поднимает Automatism-подсистемы и психику поверх фикстуры, переводит
    /// движок на стадию 3 (живой сдвиг — стадия 3) и включает пульсацию с пульсом выше порога
    /// активации дерева (<see cref="PsychicSystem.MinGlobalPulseForAutomatizmTreeActivation"/>).
    /// </summary>
    private void EnsureChainSystems()
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!InfluenceActionsImagesSystem.IsInitialized)
        InfluenceActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmSystem.IsInitialized)
        AutomatizmSystem.InitializeInstance(Engine.DataDir);
      if (!EmotionsImageSystem.IsInitialized)
        EmotionsImageSystem.InitializeInstance(Engine.DataDir);
      if (!VerbalBrocaImagesSystem.IsInitialized)
        VerbalBrocaImagesSystem.InitializeInstance(Engine.DataDir);
      if (!CommandBrocaImagesSystem.IsInitialized)
        CommandBrocaImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatismResultTracker.IsInitialized)
        AutomatismResultTracker.InitializeInstance(AutomatizmSystem.Instance);

      if (!PsychicSystem.IsInitialized)
      {
        PsychicSystem.InitializeInstance(
            AutomatizmSystem.Instance,
            AutomatizmTreeSystem.Instance,
            InfluenceActionsImagesSystem.Instance,
            InfluenceActionSystem.Instance,
            ActionsImagesSystem.Instance,
            EmotionsImageSystem.Instance,
            SensorySystem.Instance,
            VerbalBrocaImagesSystem.Instance,
            CommandBrocaImagesSystem.Instance,
            AutomatismResultTracker.Instance,
            GomeostasSystem.Instance);
      }

      if (AutomatizmTree.Tree.Children.Count == 0)
        AutomatizmTree.CreateBasicAutomatizmTree();

      // Живой сдвиг — стадия 3 (стадия 2 — только образы, D21).
      AppGlobalState.EvolutionStage = 3;

      // ApplyMultipleInfluenceActions требует работающую пульсацию; активация дерева —
      // пульс ≥ MinGlobalPulseForAutomatizmTreeActivation. Ставим через backing fields.
      typeof(GlobalTimer)
          .GetField("<IsPulsationRunning>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static)
          ?.SetValue(null, true);
      typeof(GlobalTimer)
          .GetField("<GlobalPulsCount>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static)
          ?.SetValue(null, 10);
      typeof(PsychicSystem)
          .GetField("<PulseCount>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)
          ?.SetValue(PsychicSystem.Instance, 10);

      // Активатор блокирует повторную фразовую активацию на том же пульсе
      // (_activatedFromPhrasePulse == pulseCount). Фикстура — общая на коллекцию, поэтому
      // сбрасываем счётчик, иначе тест, выполнившийся раньше, «съест» активацию следующего.
      typeof(ReflexesActivator)
          .GetField("_activatedFromPhrasePulse", BindingFlags.NonPublic | BindingFlags.Instance)
          ?.SetValue(ReflexesActivator.Instance, 0);

      // Обходим проверку TryEnsureAgentState (IsDead/IsFirstPulse — свойства).
      var gomeostasSystem = GomeostasSystem.Instance;
      var agentStateField = gomeostasSystem.GetType()
          .GetField("_agentState", BindingFlags.NonPublic | BindingFlags.Instance);
      var agentState = agentStateField?.GetValue(gomeostasSystem);
      agentState?.GetType().GetProperty("IsDead", BindingFlags.Public | BindingFlags.Instance)
          ?.SetValue(agentState, false);
      agentState?.GetType().GetProperty("IsFirstPulse", BindingFlags.Public | BindingFlags.Instance)
          ?.SetValue(agentState, false);

      // Связываем InfluenceActionSystem с PerceptionImagesSystem (фикстура не делает это автоматически).
      InfluenceActionSystem.Instance.SetPerceptionImagesSystem(PerceptionImagesSystem.Instance);
    }

    /// <summary>
    /// Условия, которые <c>SensorActivation</c> вычислит для чистого CAD-стимула: пустые списки
    /// фраз/команд/действий, тон=0, настроение=0, белый цвет. Возвращает значения, которые
    /// уйдут в дерево автоматизмов (baseId, emotionId, activityId, toneMoodId).
    /// </summary>
    private static (int BaseId, int EmotionId, int ActivityId, int ToneMoodId) CadStimulusConditions()
    {
      int baseId = (int)GomeostasSystem.Instance.GetHomeostasisState().OverallState;
      var styleIds = AppGlobalState.ActiveStyles.Select(s => s.Id).ToList();
      int emotionId = EmotionsImageSystem.Instance.CreateNewEmotionsImage(styleIds, true).Id;
      int activityId = 0; // CreateInfluenceActionsImage(пусто) → 0
      int toneMoodId = PsychicSystem.GetToneMoodID(0, 0);
      return (baseId, emotionId, activityId, toneMoodId);
    }

    /// <summary>
    /// Создаёт CadOps-образ восприятия (пустые списки, канал CadOps, заданный CadPhraseId) —
    /// образ предыдущего шага, контекст условий живого сдвига.
    /// </summary>
    /// <param name="cadPhraseId">CadPhraseId образа (узел CadOpPhrases предыдущего шага).</param>
    /// <returns>ID созданного образа восприятия.</returns>
    private static int CreatePrevCadOpImage(int cadPhraseId)
    {
      return PerceptionImagesSystem.Instance.AddPerceptionImage(
          new List<int>(),
          new List<int>(),
          AgentVisualColor.White,
          null,
          PerceptionImagesSystem.PerceptionChannel.CadOps,
          cadPhraseId);
    }

    /// <summary>
    /// Создаёт рецепт-образ текущего шага (дельта-рецепт звена, R10).
    /// </summary>
    /// <param name="sessionId">Идентификатор сессии.</param>
    /// <returns>ID образа действий; 0 — рецепт не создан.</returns>
    private static int CreateStepRecipeImage(string sessionId)
    {
      var (id, _) = ActionsImagesSystem.Instance.CreateDeltaRecipeImage(
          sessionId,
          "sketch.create,feature.extrude",
          "mass=1000;vol=9200",
          seqFrom: 1,
          seqTo: 2,
          checkUnicum: true);
      return id;
    }

    [Fact]
    public void CreateShiftAutomatizmWithContext_CreatesShiftOnPrevCadPhraseNode()
    {
      var (baseId, emotionId, activityId, toneMoodId) = CadStimulusConditions();
      int prevCadPhraseId = Engine.NextSeed();
      int prevImageId = CreatePrevCadOpImage(prevCadPhraseId);
      Assert.True(prevImageId > 0, "prev-образ не создан");

      int recipeImageId = CreateStepRecipeImage("s_live_shift_unit");
      Assert.True(recipeImageId > 0, "рецепт текущего шага не создан");

      int shiftId = AutomatizmSystem.Instance.CreateShiftAutomatizmWithContext(
          prevImageId,
          recipeImageId,
          AppGlobalState.EvolutionStage,
          baseId,
          emotionId,
          toneMoodId);

      Assert.True(shiftId > 0, "живой сдвиг не создан");

      var automatizm = AutomatizmSystem.Instance.GetAutomatizmById(shiftId);
      Assert.NotNull(automatizm);
      Assert.Equal(recipeImageId, automatizm.ActionsImageID);
      Assert.True(automatizm.BranchID > 0, "автоматизм не привязан к узлу дерева");

      // Узел сдвига несёт контекст prev-образа: CadPhraseId предыдущего шага.
      var (nodeId, node) = AutomatizmTree.FindAutomatizmTreeNodeFromCondition(
          baseId, emotionId, activityId, toneMoodId, 0, 0, 0, AgentVisualColor.White, prevCadPhraseId);
      Assert.True(nodeId > 0, "узел с контекстом prev-образа не найден");
      Assert.Equal(prevCadPhraseId, node.CadPhraseId);
      Assert.Equal(nodeId, automatizm.BranchID);
    }

    [Fact]
    public void CreateShiftAutomatizmWithContext_UsesStimulusVisualColorNode()
    {
      // Случай 124 / E186: узел сдвига обязан нести цвет документа (уровень VisualID в 9 условиях).
      // Раньше он создавался с жёстко зашитым White (=0), а CAD-стимул нёс цвет документа —
      // строгий матчинг по VisualID делал такой узел недостижимым для активации.
      var (baseId, emotionId, activityId, toneMoodId) = CadStimulusConditions();
      // Цвет документа в живом прогоне (случай 124) — код 1 (AgentVisualColor.Black).
      int documentColor = AgentVisualColor.Black;
      int prevCadPhraseId = Engine.NextSeed();
      int prevImageId = CreatePrevCadOpImage(prevCadPhraseId);
      int recipeImageId = CreateStepRecipeImage("s_live_shift_color");

      int shiftId = AutomatizmSystem.Instance.CreateShiftAutomatizmWithContext(
          prevImageId,
          recipeImageId,
          AppGlobalState.EvolutionStage,
          baseId,
          emotionId,
          toneMoodId,
          documentColor);

      Assert.True(shiftId > 0, "живой сдвиг не создан");

      // Узел сдвига находится тем же вектором условий, что и активация: с цветом документа.
      var (nodeId, node) = AutomatizmTree.FindAutomatizmTreeNodeFromCondition(
          baseId, emotionId, activityId, toneMoodId, 0, 0, 0, documentColor, prevCadPhraseId);
      Assert.True(nodeId > 0, "узел сдвига с цветом документа не найден");
      Assert.Equal(documentColor, node.VisualID);
      Assert.Equal(prevCadPhraseId, node.CadPhraseId);

      var automatizm = AutomatizmSystem.Instance.GetAutomatizmById(shiftId);
      Assert.NotNull(automatizm);
      Assert.Equal(nodeId, automatizm.BranchID);

      // Узла с тем же контекстом, но «белым» цветом, у сдвига нет: ветка не дублируется.
      var (whiteNodeId, whiteNode) = AutomatizmTree.FindAutomatizmTreeNodeFromCondition(
          baseId, emotionId, activityId, toneMoodId, 0, 0, 0, AgentVisualColor.White, prevCadPhraseId);
      Assert.True(whiteNode == null || whiteNode.ID != nodeId,
          "узел сдвига с цветом документа совпал с белым узлом");
    }

    [Fact]
    public void CreateShiftAutomatizmWithContext_StageBelowTwo_Refuses()
    {
      // Стадия 2 — только образы (D21): живой сдвиг на стадии < 2 не создаётся.
      int prevImageId = CreatePrevCadOpImage(Engine.NextSeed());
      int recipeImageId = CreateStepRecipeImage("s_live_shift_stage");

      int shiftId = AutomatizmSystem.Instance.CreateShiftAutomatizmWithContext(
          prevImageId,
          recipeImageId,
          evolutionStage: 1,
          baseId: 0,
          emotionId: 0,
          toneMoodId: 200);

      Assert.Equal(0, shiftId);
    }

    [Fact]
    public void CreateShiftAutomatizmWithContext_ZeroArguments_Refuses()
    {
      int prevImageId = CreatePrevCadOpImage(Engine.NextSeed());
      int recipeImageId = CreateStepRecipeImage("s_live_shift_zero");

      // Нет предыдущего образа — нет контекста условий.
      Assert.Equal(0, AutomatizmSystem.Instance.CreateShiftAutomatizmWithContext(
          0, recipeImageId, AppGlobalState.EvolutionStage, 0, 0, 200));

      // Нет рецепта текущего шага — нет мотора.
      Assert.Equal(0, AutomatizmSystem.Instance.CreateShiftAutomatizmWithContext(
          prevImageId, 0, AppGlobalState.EvolutionStage, 0, 0, 200));

      // Prev-образ без CadPhraseId (не CadOps-канал) — контекст не читается.
      int verbalImageId = PerceptionImagesSystem.Instance.AddPerceptionImage(
          new List<int>(), new List<int> { Engine.NextSeed() }, AgentVisualColor.White, null);
      Assert.Equal(0, AutomatizmSystem.Instance.CreateShiftAutomatizmWithContext(
          verbalImageId, recipeImageId, AppGlobalState.EvolutionStage, 0, 0, 200));
    }

    [Fact]
    public void CadStimulus_WithPrevImage_CreatesLiveShiftThroughRealPath()
    {
      // Сценарий гейта фазы D: «эскиз → послать → вытяжка → послать». На втором «Послать»
      // движок получает prevCadOpImageId (образ эскиза) и рецепт текущего шага — и создаёт
      // сдвиг «контекст prev-образа → рецепт текущего шага».
      var (baseId, emotionId, activityId, toneMoodId) = CadStimulusConditions();
      int prevCadPhraseId = Engine.NextSeed();
      int prevImageId = CreatePrevCadOpImage(prevCadPhraseId);
      int newCadPhraseId = Engine.NextSeed();
      int recipeImageId = CreateStepRecipeImage("s_live_shift_path");

      Assert.True(prevImageId > 0 && recipeImageId > 0, "предусловия не выполнены");

      var (success, err) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int>(), new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.White,
          cadPhraseId: newCadPhraseId,
          prevCadOpImageId: prevImageId,
          cadStepRecipeImageId: recipeImageId);

      Assert.True(success, "CAD-стимул не применён: " + err);

      // Сдвиг создан на узле с контекстом prev-образа (CadPhraseId предыдущего шага).
      var (nodeId, node) = AutomatizmTree.FindAutomatizmTreeNodeFromCondition(
          baseId, emotionId, activityId, toneMoodId, 0, 0, 0, AgentVisualColor.White, prevCadPhraseId);
      Assert.True(nodeId > 0, "живой сдвиг не создал узел с контекстом prev-образа");
      Assert.Equal(prevCadPhraseId, node.CadPhraseId);

      var motors = AutomatizmSystem.Instance.GetMotorsAutomatizmListFromTreeId(nodeId);
      Assert.NotNull(motors);
      Assert.Contains(motors, m => m.ActionsImageID == recipeImageId);
    }

    [Fact]
    public void CadStimulus_AfterAnotherStimulusOnSamePulse_CreatesLiveShift()
    {
      // Случай 125 / E187: в том же пульсе уже прошёл другой стимул (idle-флушер командного
      // буфера перед нажатием «Отправить»). Гейт «один фразовый стимул на пульс» молча
      // отбрасывал CAD-стимул, и живой сдвиг не создавался. Новый стимул обязан обработаться,
      // даже если фразовый путь уже занят на этом пульсе.
      var (baseId, emotionId, activityId, toneMoodId) = CadStimulusConditions();
      int prevCadPhraseId = Engine.NextSeed();
      int prevImageId = CreatePrevCadOpImage(prevCadPhraseId);
      int newCadPhraseId = Engine.NextSeed();
      int recipeImageId = CreateStepRecipeImage("s_live_shift_same_pulse");

      Assert.True(prevImageId > 0 && recipeImageId > 0, "предусловия не выполнены");

      // Первый стимул того же пульса — без CAD (аналог idle-флушера): поднимает
      // PhraseStimulusActivated и занимает фразовый путь.
      var (firstSuccess, firstErr) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int>(), new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.Black);
      Assert.True(firstSuccess, "первый стимул не применён: " + firstErr);

      // Второй стимул — CAD-нажатие «Послать» с контекстом живого сдвига.
      var (success, err) = InfluenceActionSystem.Instance.ApplyMultipleInfluenceActions(
          new List<int>(), new List<int>(), new List<int>(),
          toneId: 0, moodId: 0,
          visualColorId: AgentVisualColor.Black,
          cadPhraseId: newCadPhraseId,
          prevCadOpImageId: prevImageId,
          cadStepRecipeImageId: recipeImageId);

      Assert.True(success, "CAD-стимул не применён: " + err);

      // Сдвиг создан на узле с контекстом prev-образа (CadPhraseId предыдущего шага).
      var (nodeId, node) = AutomatizmTree.FindAutomatizmTreeNodeFromCondition(
          baseId, emotionId, activityId, toneMoodId, 0, 0, 0, AgentVisualColor.Black, prevCadPhraseId);
      Assert.True(nodeId > 0, "живой сдвиг не создал узел с контекстом prev-образа");
      Assert.Equal(prevCadPhraseId, node.CadPhraseId);

      var motors = AutomatizmSystem.Instance.GetMotorsAutomatizmListFromTreeId(nodeId);
      Assert.NotNull(motors);
      Assert.Contains(motors, m => m.ActionsImageID == recipeImageId);
    }

    [Fact]
    public void CreateShiftAutomatizmWithContext_MakesShiftStaffOnNode()
    {
      // Живой сдвиг обязан становиться штатным (Belief=2) на своём узле: без этого выбор в
      // PsychicSystem.GetAutomatizmFromNode на узле с чужим штатным (например зеркальным сдвигом
      // стадии 3) вернёт не сдвиг, а тот — CAD-стимул не исполнит рецепт текущего шага.
      var (baseId, emotionId, activityId, toneMoodId) = CadStimulusConditions();
      int prevCadPhraseId = Engine.NextSeed();
      int prevImageId = CreatePrevCadOpImage(prevCadPhraseId);
      int recipeImageId = CreateStepRecipeImage("s_live_shift_staff");
      Assert.True(prevImageId > 0 && recipeImageId > 0, "предусловия не выполнены");

      // Предусловие: на узле сдвига уже есть штатный (аналог зеркального сдвига стадии 3).
      int preNodeId = AutomatizmTree.FindOrCreateNodeByCondition(
          baseId, emotionId, 0, toneMoodId, 0, 0, 0, AgentVisualColor.White, prevCadPhraseId);
      Assert.True(preNodeId > 0, "узел сдвига не создан");
      var (otherId, other) = AutomatizmSystem.Instance.CreateNewAutomatizm(
          preNodeId, recipeImageId, checkUnicum: false,
          AutomatizmConsolidationService.AutomatizmCreationRole.Default);
      Assert.NotNull(other);
      AutomatizmSystem.Instance.SetAutomatizmBelief(other, 2);
      Assert.Equal(otherId, AutomatizmSystem.Instance.GetBelief2AutomatizmFromTreeId(preNodeId).ID);

      int shiftId = AutomatizmSystem.Instance.CreateShiftAutomatizmWithContext(
          prevImageId,
          recipeImageId,
          AppGlobalState.EvolutionStage,
          baseId,
          emotionId,
          toneMoodId);

      Assert.True(shiftId > 0, "живой сдвиг не создан");

      var shift = AutomatizmSystem.Instance.GetAutomatizmById(shiftId);
      Assert.NotNull(shift);
      Assert.Equal(2, shift.Belief);

      // Инвариант: штатный на узле ровно один, и это сдвиг — прежний снят в 0, но не удалён.
      Assert.Equal(shiftId, AutomatizmSystem.Instance.GetBelief2AutomatizmFromTreeId(preNodeId).ID);
      Assert.Equal(0, AutomatizmSystem.Instance.GetAutomatizmById(otherId).Belief);
    }
  }
}