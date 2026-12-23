using System.Collections.Generic;
using System.Linq;
using ISIDA.Common;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Регрессионные тесты обучения «рисовать» в SolidWorks: CAD-эхо стадии 2 и CAD-цепочка сдвига стадии 3.
  /// <para>
  /// Стадия 2: вербальный узел фразы («дет1») → мотор-образ CAD-рецепта (последний самодостаточный сегмент).
  /// Стадия 3: каждый следующий рецепт ответа оператора наращивает цепочку на том же вербальном якоре;
  /// эхо-пробник (Belief=0) уходит в запасные, якорь становится штатным (Belief=2) с NextID = ID цепочки.
  /// </para>
  /// </summary>
  [Collection("EngineIntegration")]
  public sealed class CadEchoAndShiftChainTests : EngineIntegrationTestBase
  {
    private readonly AutomatizmSystem _autom;
    private readonly AutomatizmChainsSystem _chains;
    private readonly MirrorAutomatizmService _mirrorService;

    public CadEchoAndShiftChainTests(EngineFixture engine) : base(engine)
    {
      EnsureAutomatismSystems();
      _autom = AutomatizmSystem.Instance;
      _chains = AutomatizmChainsSystem.Instance;
      _mirrorService = new MirrorAutomatizmService(_autom);
      _mirrorService.SetAutomatizmChainsSystem(_chains);

      ResetState(2);
    }

    #region Подготовка

    private void EnsureAutomatismSystems()
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!InfluenceActionsImagesSystem.IsInitialized)
        InfluenceActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmSystem.IsInitialized)
        AutomatizmSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatismResultTracker.IsInitialized)
        AutomatismResultTracker.InitializeInstance(AutomatizmSystem.Instance);
      if (!AutomatizmChainsSystem.IsInitialized)
        AutomatizmChainsSystem.InitializeInstance(AutomatizmSystem.Instance);

      if (AutomatizmTreeSystem.Instance.Tree.Children.Count == 0)
        AutomatizmTreeSystem.Instance.CreateBasicAutomatizmTree();
    }

    private void ResetState(int stage)
    {
      AppGlobalState.EvolutionStage = stage;
      _mirrorService.ResetDialogMirror();
      _autom.DeleteAllAutomatizm();
      AutomatismResultTracker.Instance.ClearHistory();
      GlobalTimer.Reset();
    }

    /// <summary>Создаёт образ CAD-рецепта (звено CadOps по контракту Params).</summary>
    private int CreateRecipe(string sessionId, int seqFrom, int seqTo)
    {
      var (id, _) = ActionsImagesSystem.Instance.CreateDeltaRecipeImage(
          sessionId, "cad.sketch.create cad.extrude", "fp-" + seqTo, seqFrom, seqTo, checkUnicum: true);
      Assert.True(id > 0, "образ рецепта не создан");
      return id;
    }

    /// <summary>Создаёт вербальный образ действий (фраза без моторной части и без Params).</summary>
    private int CreatePhraseImage(int phraseId)
    {
      var (id, _) = ActionsImagesSystem.Instance.CreateNewActionsImage(
          kind: 0,
          actIdList: null,
          phraseIdList: new List<int> { phraseId },
          toneId: 0,
          moodId: 0,
          checkUnicum: true);
      Assert.True(id > 0, "вербальный образ не создан");
      return id;
    }

    /// <summary>Создаёт автоматизм-якорь (эхо-пробник) на узле с заданным мотором.</summary>
    private Automatizm CreateAnchor(int nodeId, int actionsImageId)
    {
      var (id, atmz) = _autom.CreateNewAutomatizm(
          nodeId, actionsImageId, true, AutomatizmConsolidationService.AutomatizmCreationRole.Echo);
      Assert.NotNull(atmz);
      atmz.Count = 0;
      return _autom.GetAutomatizmById(id);
    }

    #endregion

    #region Стадия 2: CAD-эхо

    [Fact]
    public void TryCreateStage2CadEcho_WithRecipe_CreatesEchoWithRecipeMotor()
    {
      ResetState(2);
      int nodeId = Engine.NextSeed();
      int recipeId = CreateRecipe("s2-" + Engine.NextSeed(), 1, 2);

      int echoId = _mirrorService.TryCreateStage2CadEcho(nodeId, recipeId);

      Assert.True(echoId > 0);
      var echo = _autom.GetAutomatizmById(echoId);
      Assert.NotNull(echo);
      Assert.Equal(nodeId, echo.BranchID);
      Assert.Equal(recipeId, echo.ActionsImageID);
      Assert.Equal(0, echo.Usefulness);
      Assert.Equal(0, echo.Count);
      Assert.Equal(0, echo.Belief);
      Assert.Equal(0, echo.NextID);
    }

    [Fact]
    public void TryCreateStage2CadEcho_SameRecipeTwice_DoesNotDuplicate()
    {
      ResetState(2);
      int nodeId = Engine.NextSeed();
      int recipeId = CreateRecipe("s2-dup-" + Engine.NextSeed(), 1, 2);

      int first = _mirrorService.TryCreateStage2CadEcho(nodeId, recipeId);
      int second = _mirrorService.TryCreateStage2CadEcho(nodeId, recipeId);

      Assert.True(first > 0);
      Assert.Equal(first, second);
      Assert.Single(_autom.GetMotorsAutomatizmListFromTreeId(nodeId), a => a.ActionsImageID == recipeId);
    }

    [Fact]
    public void TryCreateStage2CadEcho_NonCadImage_ReturnsZero()
    {
      ResetState(2);
      int nodeId = Engine.NextSeed();
      int phraseImageId = CreatePhraseImage(Engine.NextSeed());

      int echoId = _mirrorService.TryCreateStage2CadEcho(nodeId, phraseImageId);

      Assert.Equal(0, echoId);
    }

    [Fact]
    public void TryCreateStage2CadEcho_StageNot2_ReturnsZero()
    {
      ResetState(3);
      int nodeId = Engine.NextSeed();
      int recipeId = CreateRecipe("s3-" + Engine.NextSeed(), 1, 2);

      int echoId = _mirrorService.TryCreateStage2CadEcho(nodeId, recipeId);

      Assert.Equal(0, echoId);
    }

    #endregion

    #region AppendChainLink

    [Fact]
    public void AppendChainLink_ReroutesPreviousTerminal()
    {
      ResetState(3);
      string sessionId = "app-" + Engine.NextSeed();
      int r0 = CreateRecipe(sessionId, 1, 1);
      int r1 = CreateRecipe(sessionId, 2, 2);
      int r2 = CreateRecipe(sessionId, 3, 3);

      var links = new List<AutomatizmChainsSystem.ChainLink>
      {
        new AutomatizmChainsSystem.ChainLink
        {
          ActionsImageId = r0, SuccessNextLink = 0, FailureNextLink = 0, Description = "Звено 0"
        }
      };
      var (chainId, _) = _chains.AddAutomatizmChain("CAD-тест", "тест", links, treeNodeId: 0, startAutomatizmId: 1);
      Assert.True(chainId > 0);

      var (link1, _) = _chains.AppendChainLink(chainId, r1, "Звено 1");
      var (link2, _) = _chains.AppendChainLink(chainId, r2, "Звено 2");

      Assert.Equal(2, link1);
      Assert.Equal(3, link2);

      var stored = _chains.GetChainLinks(chainId).OrderBy(l => l.ID).ToList();
      Assert.Equal(3, stored.Count);
      Assert.Equal(link1, stored[0].SuccessNextLink);
      Assert.Equal(link2, stored[1].SuccessNextLink);
      Assert.Equal(0, stored[2].SuccessNextLink);
      Assert.Equal(0, stored[2].FailureNextLink);
      Assert.True(_chains.ValidateChain(chainId).IsValid);
    }

    [Fact]
    public void AppendChainLink_DuplicateImageInSameChain_ReturnsZero()
    {
      ResetState(3);
      string sessionId = "app-dup-" + Engine.NextSeed();
      int r0 = CreateRecipe(sessionId, 1, 1);
      int r1 = CreateRecipe(sessionId, 2, 2);

      var links = new List<AutomatizmChainsSystem.ChainLink>
      {
        new AutomatizmChainsSystem.ChainLink { ActionsImageId = r0 }
      };
      var (chainId, _) = _chains.AddAutomatizmChain("CAD-тест-дубль", "тест", links, treeNodeId: 0, startAutomatizmId: 1);

      var (first, _) = _chains.AppendChainLink(chainId, r1, "Звено 1");
      var (second, warnings) = _chains.AppendChainLink(chainId, r1, "Звено 1 повтор");

      Assert.True(first > 0);
      Assert.Equal(0, second);
      Assert.NotEmpty(warnings);
      Assert.Equal(2, _chains.GetChainLinks(chainId).Count);
    }

    #endregion

    #region Стадия 3: CAD-сдвиг-цепочка

    [Fact]
    public void TryCreateMirrorFromPendingOperatorResponse_CadBranch_CreatesChainOnAnchor()
    {
      ResetState(3);
      string sessionId = "s3-" + Engine.NextSeed();
      int anchorNodeId = Engine.NextSeed();
      int responseNodeId = Engine.NextSeed();
      int plateRecipe = CreateRecipe(sessionId, 1, 1);
      int cutRecipe = CreateRecipe(sessionId, 2, 2);

      var anchor = CreateAnchor(anchorNodeId, plateRecipe);
      _mirrorService.StartDialogMirrorForExistingAutomatizm(anchorNodeId);
      _mirrorService.RegisterOperatorResponse(CreatePhraseImage(Engine.NextSeed()), responseNodeId, hasVerbalPart: true);

      int shiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(cutRecipe);

      Assert.Equal(anchor.ID, shiftId);
      var shift = _autom.GetAutomatizmById(shiftId);
      Assert.NotNull(shift);
      Assert.Equal(2, shift.Belief);
      Assert.True(shift.NextID > 0, "якорь должен быть привязан к цепочке");
      Assert.Equal(plateRecipe, shift.ActionsImageID);

      var chain = _chains.GetChain(shift.NextID);
      Assert.NotNull(chain);
      Assert.Equal(anchor.ID, chain.StartAutomatizmId);
      var links = _chains.GetChainLinks(chain.ID).OrderBy(l => l.ID).ToList();
      Assert.Equal(2, links.Count);
      Assert.Equal(plateRecipe, links[0].ActionsImageId);
      Assert.Equal(cutRecipe, links[1].ActionsImageId);
      Assert.Equal(links[1].ID, links[0].SuccessNextLink);
      Assert.Equal(0, links[1].SuccessNextLink);
      Assert.Equal(0, links[1].FailureNextLink);
      Assert.True(_chains.ValidateChain(chain.ID).IsValid);
    }

    [Fact]
    public void TryCreateMirrorFromPendingOperatorResponse_CadBranch_GrowsChainAndKeepsAnchor()
    {
      ResetState(3);
      string sessionId = "s3-grow-" + Engine.NextSeed();
      int anchorNodeId = Engine.NextSeed();
      int responseNodeId = Engine.NextSeed();
      int plateRecipe = CreateRecipe(sessionId, 1, 1);
      int cutRecipe = CreateRecipe(sessionId, 2, 2);
      int holeRecipe = CreateRecipe(sessionId, 3, 3);

      var anchor = CreateAnchor(anchorNodeId, plateRecipe);
      _mirrorService.StartDialogMirrorForExistingAutomatizm(anchorNodeId);

      _mirrorService.RegisterOperatorResponse(CreatePhraseImage(Engine.NextSeed()), responseNodeId, hasVerbalPart: true);
      int firstShiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(cutRecipe);
      int chainId = _autom.GetAutomatizmById(firstShiftId).NextID;

      _mirrorService.RegisterOperatorResponse(CreatePhraseImage(Engine.NextSeed()), Engine.NextSeed(), hasVerbalPart: true);
      int secondShiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(holeRecipe);

      Assert.Equal(anchor.ID, firstShiftId);
      Assert.Equal(anchor.ID, secondShiftId);
      Assert.Equal(chainId, _autom.GetAutomatizmById(secondShiftId).NextID);

      var links = _chains.GetChainLinks(chainId).OrderBy(l => l.ID).ToList();
      Assert.Equal(3, links.Count);
      Assert.Equal(holeRecipe, links[2].ActionsImageId);
      Assert.Equal(links[2].ID, links[1].SuccessNextLink);
      Assert.Equal(0, links[2].SuccessNextLink);
    }

    [Fact]
    public void TryCreateMirrorFromPendingOperatorResponse_CadBranch_DuplicateRecipe_DoesNotGrowChain()
    {
      ResetState(3);
      string sessionId = "s3-dup-" + Engine.NextSeed();
      int anchorNodeId = Engine.NextSeed();
      int responseNodeId = Engine.NextSeed();
      int plateRecipe = CreateRecipe(sessionId, 1, 1);
      int cutRecipe = CreateRecipe(sessionId, 2, 2);

      var anchor = CreateAnchor(anchorNodeId, plateRecipe);
      _mirrorService.StartDialogMirrorForExistingAutomatizm(anchorNodeId);

      _mirrorService.RegisterOperatorResponse(CreatePhraseImage(Engine.NextSeed()), responseNodeId, hasVerbalPart: true);
      int shiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(cutRecipe);
      int chainId = _autom.GetAutomatizmById(shiftId).NextID;

      _mirrorService.RegisterOperatorResponse(CreatePhraseImage(Engine.NextSeed()), Engine.NextSeed(), hasVerbalPart: true);
      int againShiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(cutRecipe);

      Assert.Equal(anchor.ID, againShiftId);
      Assert.Equal(2, _chains.GetChainLinks(chainId).Count);
    }

    [Fact]
    public void TryCreateMirrorFromPendingOperatorResponse_VerbalAnchor_FallsBackToVerbalShift()
    {
      ResetState(3);
      string sessionId = "s3-verb-" + Engine.NextSeed();
      int anchorNodeId = Engine.NextSeed();
      int responseNodeId = Engine.NextSeed();
      int anchorPhraseImage = CreatePhraseImage(Engine.NextSeed());
      int responseImage = CreatePhraseImage(Engine.NextSeed());
      int cutRecipe = CreateRecipe(sessionId, 2, 2);

      var anchor = CreateAnchor(anchorNodeId, anchorPhraseImage);
      _mirrorService.StartDialogMirrorForExistingAutomatizm(anchorNodeId);
      _mirrorService.RegisterOperatorResponse(responseImage, responseNodeId, hasVerbalPart: true);

      int shiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(cutRecipe);

      // CAD-ветка не применилась: создан обычный вербальный сдвиг с мотором-образом ответа, без цепочки.
      Assert.True(shiftId > 0);
      Assert.NotEqual(anchor.ID, shiftId);
      var shift = _autom.GetAutomatizmById(shiftId);
      Assert.NotNull(shift);
      Assert.Equal(anchorNodeId, shift.BranchID);
      Assert.Equal(responseImage, shift.ActionsImageID);
      Assert.Equal(0, shift.NextID);
      Assert.Equal(2, shift.Belief);
    }

    [Fact]
    public void ResetDialogMirror_ResetsCadAnchor_NextSequenceBuildsNewChain()
    {
      ResetState(3);
      string sessionId = "s3-reset-" + Engine.NextSeed();
      int firstAnchorNode = Engine.NextSeed();
      int secondAnchorNode = Engine.NextSeed();
      int plateRecipe = CreateRecipe(sessionId, 1, 1);
      int cutRecipe = CreateRecipe(sessionId, 2, 2);
      int secondPlate = CreateRecipe(sessionId, 3, 3);
      int holeRecipe = CreateRecipe(sessionId, 4, 4);

      var firstAnchor = CreateAnchor(firstAnchorNode, plateRecipe);
      _mirrorService.StartDialogMirrorForExistingAutomatizm(firstAnchorNode);
      _mirrorService.RegisterOperatorResponse(CreatePhraseImage(Engine.NextSeed()), Engine.NextSeed(), hasVerbalPart: true);
      int firstShiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(cutRecipe);
      int firstChainId = _autom.GetAutomatizmById(firstShiftId).NextID;

      // Истечение окна ожидания или клик по плашке: сброс зеркала рвёт последовательность.
      _mirrorService.ResetDialogMirror();

      var secondAnchor = CreateAnchor(secondAnchorNode, secondPlate);
      _mirrorService.StartDialogMirrorForExistingAutomatizm(secondAnchorNode);
      _mirrorService.RegisterOperatorResponse(CreatePhraseImage(Engine.NextSeed()), Engine.NextSeed(), hasVerbalPart: true);
      int secondShiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(holeRecipe);

      Assert.Equal(secondAnchor.ID, secondShiftId);
      int secondChainId = _autom.GetAutomatizmById(secondShiftId).NextID;
      Assert.True(secondChainId > 0);
      Assert.NotEqual(firstChainId, secondChainId);
      Assert.Equal(secondAnchorNode, _autom.GetAutomatizmById(secondShiftId).BranchID);

      var links = _chains.GetChainLinks(secondChainId).OrderBy(l => l.ID).ToList();
      Assert.Equal(2, links.Count);
      Assert.Equal(secondPlate, links[0].ActionsImageId);
      Assert.Equal(holeRecipe, links[1].ActionsImageId);
    }

    [Fact]
    public void TryCreateMirrorFromPendingOperatorResponse_ZeroRecipe_KeepsVerbalBehavior()
    {
      ResetState(3);
      int anchorNodeId = Engine.NextSeed();
      int responseNodeId = Engine.NextSeed();
      int anchorPhraseImage = CreatePhraseImage(Engine.NextSeed());
      int responseImage = CreatePhraseImage(Engine.NextSeed());

      var anchor = CreateAnchor(anchorNodeId, anchorPhraseImage);
      _mirrorService.StartDialogMirrorForExistingAutomatizm(anchorNodeId);
      _mirrorService.RegisterOperatorResponse(responseImage, responseNodeId, hasVerbalPart: true);

      int shiftId = _mirrorService.TryCreateMirrorFromPendingOperatorResponse(0);

      Assert.True(shiftId > 0);
      Assert.NotEqual(anchor.ID, shiftId);
      Assert.Equal(0, _autom.GetAutomatizmById(shiftId).NextID);
    }

    #endregion
  }
}
