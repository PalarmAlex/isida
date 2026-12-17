using System.Collections.Generic;
using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using ISIDA.Psychic.Importance;
using ISIDA.Psychic.Memory.Episodic;
using ISIDA.Psychic.Understanding;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Тесты гейта этапа «Образ сессии» (§3.7 ТЗ <c>velum_tz_cadops_replay.md</c>):
  /// публичный API движка <see cref="ActionsImagesSystem.CreateRecipeImage"/> и запись эпизода
  /// <see cref="EpisodicMemorySystem.SaveNewEpisode"/> для завершённой CAD-сессии.
  /// <para>
  /// Проверяется: образ рецепта несёт только якорные <c>Params</c> (<c>sessionId</c>,
  /// <c>token_sequence</c>, <c>fingerprint</c>), CAD-паттерны НЕ попадают в
  /// <c>CommandPatternIdList</c>/<c>ActIdList</c>/<c>PhraseIdList</c>; повторный вызов с тем же
  /// <c>sessionId</c> не плодит дублей; на стадии ниже 4 <c>SaveNewEpisode</c> возвращает −1
  /// (не падает); на стадии 4 записанная значимость читается через
  /// <see cref="ObjectImportanceService.GetObjectImportanceValue"/>.
  /// </para>
  /// </summary>
  [Collection("EngineIntegration")]
  public sealed class CadRecipeImageTests : EngineIntegrationTestBase
  {
    public CadRecipeImageTests(EngineFixture engine) : base(engine)
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!ProblemTreeSystem.IsInitialized)
        ProblemTreeSystem.InitializeInstance(Engine.DataDir);
      if (!UnderstandingTreeSystem.IsInitialized)
        UnderstandingTreeSystem.InitializeInstance(Engine.DataDir);
      if (!EpisodicMemorySystem.IsInitialized)
      {
        EpisodicMemorySystem.InitializeInstance(
            Engine.DataDir,
            AutomatizmTreeSystem.Instance,
            ProblemTreeSystem.Instance,
            UnderstandingTreeSystem.Instance,
            InformationEnvironmentSystem.Instance,
            GomeostasSystem.Instance,
            ActionsImagesSystem.Instance);
      }
    }

    private static ActionsImagesSystem ActionImages => ActionsImagesSystem.Instance;

    private string UniqueSessionId()
    {
      return "s_test_" + Engine.NextSeed();
    }

    #region CreateRecipeImage — публичный API образа рецепта (§3.7)

    [Fact]
    public void CreateRecipeImage_CarriesAnchorParams_AndNoPatternLists()
    {
      string sessionId = UniqueSessionId();
      const string tokens = "cad.sketch.create cad.plane.front cad.feature.extrude";
      const string fingerprint = "mass=1,vol=2,bbox=3,4,5";

      var (id, image) = ActionImages.CreateRecipeImage(sessionId, tokens, fingerprint, checkUnicum: true);

      Assert.True(id > 0, "образ рецепта не создан");
      Assert.NotNull(image);
      Assert.Equal(sessionId, image.Params["sessionId"]);
      Assert.Equal(tokens, image.Params["token_sequence"]);
      Assert.Equal(fingerprint, image.Params["fingerprint"]);

      // CAD-паттерны не кладутся в списки команд/действий/фраз (§2.3, §3.7).
      Assert.Empty(image.CommandPatternIdList);
      Assert.Empty(image.ActIdList);
      Assert.Empty(image.PhraseIdList);
      Assert.Equal(0, image.Kind);
    }

    [Fact]
    public void CreateRecipeImage_SameSessionTwice_ReturnsSameId()
    {
      string sessionId = UniqueSessionId();

      var first = ActionImages.CreateRecipeImage(sessionId, "cad.sketch.create", "mass=1", checkUnicum: true);
      var second = ActionImages.CreateRecipeImage(sessionId, "cad.sketch.create", "mass=1", checkUnicum: true);

      Assert.True(first.Id > 0);
      Assert.Equal(first.Id, second.Id);
    }

    [Fact]
    public void CreateRecipeImage_DifferentSessions_ReturnDifferentIds()
    {
      var first = ActionImages.CreateRecipeImage(UniqueSessionId(), "cad.sketch.create", "mass=1");
      var second = ActionImages.CreateRecipeImage(UniqueSessionId(), "cad.sketch.create", "mass=1");

      Assert.True(first.Id > 0 && second.Id > 0);
      Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void CreateRecipeImage_EmptySessionId_ReturnsZeroAndNull()
    {
      var result = ActionImages.CreateRecipeImage(string.Empty, "cad.sketch.create", "mass=1");

      Assert.Equal(0, result.Id);
      Assert.Null(result.Image);
    }

    [Fact]
    public void CreateRecipeImage_SemicolonInValues_ReplacedByComma()
    {
      // §3.7: формат Params — key=value;key=value, разделитель `;` без экранирования,
      // поэтому `;` в значении ломает персистенцию (fingerprint вида mass=…;vol=…).
      string sessionId = UniqueSessionId();
      const string fingerprint = "mass=1.23123325;vol=0.00015684500000000002;bbox=0.1,0.1235,0.0127";

      var (id, image) = ActionImages.CreateRecipeImage(sessionId, "cad.sketch.create", fingerprint);

      Assert.True(id > 0);
      Assert.Equal("mass=1.23123325,vol=0.00015684500000000002,bbox=0.1,0.1235,0.0127",
          image.Params["fingerprint"]);
      Assert.Equal(sessionId, image.Params["sessionId"]);

      // Round-trip через персистенцию: ровно три якорных ключа, лишние не появляются.
      var parsed = AddUtils.ParseParams(AddUtils.ParamsToString(image.Params));
      Assert.Equal(3, parsed.Count);
      Assert.Equal("mass=1.23123325,vol=0.00015684500000000002,bbox=0.1,0.1235,0.0127",
          parsed["fingerprint"]);
      Assert.True(parsed.ContainsKey("sessionId"));
      Assert.True(parsed.ContainsKey("token_sequence"));
      Assert.False(parsed.ContainsKey("vol"));
      Assert.False(parsed.ContainsKey("bbox"));
    }

    [Fact]
    public void CreateRecipeImage_NullOptionalParams_OnlySessionIdInParams()
    {
      string sessionId = UniqueSessionId();

      var (id, image) = ActionImages.CreateRecipeImage(sessionId, null, null);

      Assert.True(id > 0);
      Assert.Equal(sessionId, image.Params["sessionId"]);
      Assert.False(image.Params.ContainsKey("token_sequence"));
      Assert.False(image.Params.ContainsKey("fingerprint"));
    }

    #endregion

    #region SaveNewEpisode — стадия эволюции и значимость

    [Fact]
    public void SaveNewEpisode_StageBelow4_ReturnsMinusOne()
    {
      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 3;
      try
      {
        int savedId = EpisodicMemorySystem.Instance.SaveNewEpisode(
            Engine.NextSeed(), Engine.NextSeed(), effect: 1, stimulsEffect: 1);

        Assert.Equal(-1, savedId);
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }
    }

    [Fact]
    public void SaveNewEpisode_Stage4_WritesEpisode_AndImportanceIsReadable()
    {
      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 4;
      try
      {
        int triggerId = Engine.NextSeed();
        int actionId = Engine.NextSeed();

        int nodeId = EpisodicMemorySystem.Instance.SaveNewEpisode(
            triggerId, actionId, effect: 1, stimulsEffect: 1);

        Assert.True(nodeId > 0, "эпизод не записан на стадии 4");

        var conditions = EpisodicMemorySystem.Instance.GetCurrentConditions();
        var importance = ObjectImportanceService.GetObjectImportanceValue(
            EpisodicMemorySystem.Instance.Tree,
            EpisodicMemorySystem.Instance.TreeLogic,
            triggerId,
            conditions.BaseId,
            conditions.EmotionId,
            conditions.UnderstandingNodeId,
            conditions.NodePid);

        Assert.NotNull(importance.Obj);
        Assert.Equal(1, importance.Value);
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
      }
    }

    #endregion

    #region CreateDeltaRecipeImage — образ звена CadOps-цепочки (ТЗ CadOps R10)

    [Fact]
    public void CreateDeltaRecipeImage_CarriesLinkContractParams()
    {
      string sessionId = UniqueSessionId();
      const string tokens = "cad.sketch.create cad.plane.front";
      const string fingerprint = "mass=0,785;vol=0,00001;bbox=0,04,0,025,0,01";

      var (id, image) = ActionImages.CreateDeltaRecipeImage(
          sessionId, tokens, fingerprint, seqFrom: 1, seqTo: 2, checkUnicum: true);

      Assert.True(id > 0, "образ звена не создан");
      Assert.NotNull(image);

      string resolvedSessionId;
      int resolvedFrom;
      int resolvedTo;
      string resolvedFingerprint;
      Assert.True(CadOpsLinkContract.TryResolve(
          image.Params, out resolvedSessionId, out resolvedFrom, out resolvedTo, out resolvedFingerprint));
      Assert.Equal(sessionId, resolvedSessionId);
      Assert.Equal(1, resolvedFrom);
      Assert.Equal(2, resolvedTo);
      Assert.True(CadOpsLinkContract.IsCadLinkParams(image.Params));

      // Точка с запятой в отпечатке не должна ломать формат Params (разделитель «;»).
      Assert.DoesNotContain(";", image.Params[CadOpsLinkContract.FingerprintAfterKey]);
      Assert.Equal(tokens, image.Params[CadOpsLinkContract.TokenSequenceKey]);
    }

    [Fact]
    public void CreateDeltaRecipeImage_InvalidRange_ReturnsEmpty()
    {
      string sessionId = UniqueSessionId();

      Assert.Equal(0, ActionImages.CreateDeltaRecipeImage(sessionId, "t", "f", 0, 2).Id);
      Assert.Equal(0, ActionImages.CreateDeltaRecipeImage(sessionId, "t", "f", 3, 2).Id);
      Assert.Equal(0, ActionImages.CreateDeltaRecipeImage(null, "t", "f", 1, 2).Id);
    }

    [Fact]
    public void CadOpsLinkContract_TryResolve_RejectsIncompleteParams()
    {
      var missingSeq = new Dictionary<string, string>
      {
        { CadOpsLinkContract.SessionIdKey, "s_1" }
      };
      var reversed = CadOpsLinkContract.BuildLinkParams("s_1", null, null, 3, 2);

      string sessionId;
      int seqFrom;
      int seqTo;
      string fingerprintAfter;

      Assert.False(CadOpsLinkContract.TryResolve(null, out sessionId, out seqFrom, out seqTo, out fingerprintAfter));
      Assert.False(CadOpsLinkContract.TryResolve(missingSeq, out sessionId, out seqFrom, out seqTo, out fingerprintAfter));
      Assert.False(CadOpsLinkContract.TryResolve(reversed, out sessionId, out seqFrom, out seqTo, out fingerprintAfter));
      Assert.False(CadOpsLinkContract.IsCadLinkParams(missingSeq));
    }

    #endregion
  }
}
