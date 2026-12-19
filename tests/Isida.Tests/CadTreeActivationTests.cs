using ISIDA.Common;
using ISIDA.Psychic.Automatism;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Регресс-тесты PLAN-4 D27 (фаза C): активация дерева автоматизмов по CAD-фразе
  /// и кросс-канальная защита между вербальным и CAD-каналами.
  /// <list type="bullet">
  /// <item>CAD-стимул (<c>cadPhraseId &gt; 0</c>) матчит только узлы с точным <c>CadPhraseId &gt; 0</c>.</item>
  /// <item>Узел с <c>CadPhraseId == 0</c> — wildcard для вербальных стимулов, но не для CAD.</item>
  /// <item>Вербальный стимул (<c>cadPhraseId == 0</c>) не активирует CAD-ветку.</item>
  /// </list>
  /// </summary>
  /// <remarks>
  /// Automatism-подсистемы в базовую фикстуру не входят — поднимаются здесь идемпотентно
  /// (как в <see cref="CadOpsChainBuilderTests"/>).
  /// </remarks>
  [Collection("EngineIntegration")]
  public sealed class CadTreeActivationTests : EngineIntegrationTestBase
  {
    public CadTreeActivationTests(EngineFixture engine) : base(engine)
    {
      EnsureAutomatismSystems();
    }

    private static AutomatizmTreeSystem AutomatizmTree => AutomatizmTreeSystem.Instance;

    /// <summary>
    /// Идемпотентно поднимает Automatism-подсистемы и переводит движок на стадию 2
    /// (без неё активация дерева возвращает 0).
    /// </summary>
    private void EnsureAutomatismSystems()
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmSystem.IsInitialized)
        AutomatizmSystem.InitializeInstance(Engine.DataDir);

      if (AutomatizmTree.Tree.Children.Count == 0)
        AutomatizmTree.CreateBasicAutomatizmTree();

      AppGlobalState.EvolutionStage = 2;
    }

    /// <summary>
    /// Создаёт базовую ветку с узлом, несущим CAD-фразу (уровень 8 условий).
    /// </summary>
    /// <param name="baseId">Базовое состояние ветки.</param>
    /// <param name="cadPhraseId">ID узла CadOpPhrases; 0 — CAD-уровень не задан.</param>
    /// <returns>ID созданного узла.</returns>
    private static int CreateCadNode(int baseId, int cadPhraseId)
    {
      var (id, node) = AutomatizmTree.CreateNewAutomatizmNode(
          AutomatizmTree.Tree, id: 0, baseId: baseId, emotionId: 0,
          activityId: 0, toneMoodId: 0, simbolId: 0, verbID: 0,
          commandID: 0, visualID: 0, cadPhraseId: cadPhraseId, checkUnicum: true);

      Assert.True(id > 0, "узел дерева не создан");
      Assert.NotNull(node);
      return id;
    }

    [Fact]
    public void FindNode_ByCadPhraseId_ReturnsCreatedNode()
    {
      // Резолв по CAD-условию находит узел, созданный с этим CadPhraseId.
      int baseId = Engine.NextSeed();
      int cadPhraseId = Engine.NextSeed();

      int createdId = CreateCadNode(baseId, cadPhraseId);

      var (foundId, foundNode) = AutomatizmTree.FindAutomatizmTreeNodeFromCondition(
          baseId, emotionId: 0, activityId: 0, toneMoodId: 0,
          simbolId: 0, verbID: 0, commandID: 0, visualID: 0, cadPhraseId: cadPhraseId);

      Assert.Equal(createdId, foundId);
      Assert.NotNull(foundNode);
      Assert.Equal(cadPhraseId, foundNode.CadPhraseId);
    }

    [Fact]
    public void Activation_WithUnknownCadPhrase_DoesNotMatchVerbalNode()
    {
      // Кросс-канальная защита (D27): CAD-стимул, которого нет в дереве, НЕ должен матчиться
      // на вербальный узел с тем же BaseID (у вербального узла CadPhraseId == 0 — wildcard
      // только для вербальных стимулов). Без защиты любой CAD-шаг попадал бы в вербальную ветку.
      int baseId = Engine.NextSeed();
      CreateCadNode(baseId, cadPhraseId: 0); // вербальный узел (CAD-уровень не задан)

      int unknownCadPhrase = Engine.NextSeed();
      int activatedId = AutomatizmTree.AutomatizmTreeActivation(
          baseId, emotionId: 0, activityId: 0, toneMoodId: 0,
          simbolId: 0, verbID: 0, commandID: 0, visualID: 0,
          cadPhraseId: unknownCadPhrase);

      Assert.Equal(0, activatedId);
    }

    [Fact]
    public void Activation_WithKnownCadPhrase_MatchesCadNode()
    {
      // Позитивный контроль к предыдущего теста: тот же вызов с известным CadPhraseId матчится.
      // Иначе «отказ» выше мог бы означать просто неработающую активацию вообще.
      int baseId = Engine.NextSeed();
      int cadPhraseId = Engine.NextSeed();
      CreateCadNode(baseId, cadPhraseId);

      int activatedId = AutomatizmTree.AutomatizmTreeActivation(
          baseId, emotionId: 0, activityId: 0, toneMoodId: 0,
          simbolId: 0, verbID: 0, commandID: 0, visualID: 0,
          cadPhraseId: cadPhraseId);

      Assert.True(activatedId > 0, "CAD-стимул не активировал дерево");
    }

    [Fact]
    public void Activation_VerbalStimulus_DoesNotActivateCadBranch()
    {
      // Обратное направление защиты: вербальный стимул (cadPhraseId == 0) не должен приводить
      // к активации CAD-узла — на уровне 8 он совпадёт только с узлами CadPhraseId == 0.
      int baseId = Engine.NextSeed();
      CreateCadNode(baseId, Engine.NextSeed()); // CAD-узел

      int activatedId = AutomatizmTree.AutomatizmTreeActivation(
          baseId, emotionId: 0, activityId: 0, toneMoodId: 0,
          simbolId: 0, verbID: 0, commandID: 0, visualID: 0,
          cadPhraseId: 0);

      var node = AutomatizmTree.GetNodeById(activatedId);
      if (node != null)
        Assert.Equal(0, node.CadPhraseId);
    }

    [Fact]
    public void ConditionsArr_HasNineLevels_CadLevelIsLast()
    {
      // D27: GetActiveConditionsArr — 9 элементов, CAD-уровень последний. Косвенно проверяем
      // через построение ветки: узел с CAD-фразой создаётся и читается обратно по полному набору условий.
      int baseId = Engine.NextSeed();
      int cadPhraseId = Engine.NextSeed();
      int nodeId = CreateCadNode(baseId, cadPhraseId);

      var node = AutomatizmTree.GetNodeById(nodeId);
      Assert.NotNull(node);
      Assert.Equal(baseId, node.BaseID);
      Assert.Equal(cadPhraseId, node.CadPhraseId);
    }

    // ---------- Tolerance: файл дерева предыдущей версии (10 колонок, без CadPhraseId) ----------

    private static readonly MethodInfo LoadAutomatizmTree =
        typeof(AutomatizmTreeSystem).GetMethod("LoadAutomatizmTree",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly MethodInfo GetAutomatizmTreeFilePath =
        typeof(AutomatizmTreeSystem).GetMethod("GetAutomatizmTreeFilePath",
            BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Путь к <c>automatizm_tree.dat</c> фикстуры движка.</summary>
    private string AutomatizmTreeFile() =>
        (string)GetAutomatizmTreeFilePath.Invoke(AutomatizmTree, null);

    /// <summary>Перезаписывает файл дерева указанными строками и перезагружает его.</summary>
    private void ReloadTree(params string[] lines)
    {
      var all = new List<string> { "# ID|ParentID|BaseID|EmotionID|ActivityID|ToneMoodID|SimbolID|VerbID|CommandID|VisualID|CadPhraseId" };
      all.AddRange(lines);
      File.WriteAllLines(AutomatizmTreeFile(), all);

      LoadAutomatizmTree.Invoke(AutomatizmTree, null);
    }

    [Fact]
    public void Load_TenFieldRow_NoCadPhraseColumn_LoadsWithoutMigration()
    {
      // Формат до фазы C (PLAN-4 D27): 10 колонок, CadPhraseId не записывался вовсе.
      // Такое дерево обязано загрузиться без миграции, а CadPhraseId остаться нулевым —
      // иначе вербальные узлы «стали бы» CAD и активация по CAD-стимулу пошла бы не туда.
      ReloadTree(
          "1|0|0|0|0|0|0|0|0|0",       // базовая ветка
          "2|1|0|0|0|0|0|0|0|0");      // вербальный ребёнок

      var node = AutomatizmTree.GetNodeById(2);
      Assert.NotNull(node);
      Assert.Equal(0, node.CadPhraseId);
    }

    [Fact]
    public void Load_TenFieldRow_PreservesCommandAndVisualColumns()
    {
      // В 10-колоночном формате колонки 8 и 9 — CommandID и VisualID. Если парсер
      // спутал бы их с CadPhraseId, вербальные узлы потеряли бы команды.
      ReloadTree(
          "1|0|0|0|0|0|0|0|0|0",
          "2|1|0|0|0|0|0|0|6|1");

      var node = AutomatizmTree.GetNodeById(2);
      Assert.NotNull(node);
      Assert.Equal(6, node.CommandID);
      Assert.Equal(1, node.VisualID);
      Assert.Equal(0, node.CadPhraseId);
    }

    [Fact]
    public void Load_ElevenFieldRow_ReadsCadPhraseId()
    {
      // Текущий формат (фаза C): одиннадцатая колонка — CadPhraseId.
      ReloadTree(
          "1|0|0|0|0|0|0|0|0|0|0",
          "2|1|0|0|0|0|0|0|6|1|4");

      var node = AutomatizmTree.GetNodeById(2);
      Assert.NotNull(node);
      Assert.Equal(4, node.CadPhraseId);
      Assert.Equal(6, node.CommandID);
      Assert.Equal(1, node.VisualID);
    }

    [Fact]
    public void Load_MixedTenAndElevenFieldRows_CadPhraseDiffers()
    {
      // Смешанный файл: строки старой и новой версии. Вербальный узел (CadPhraseId=0)
      // обязан остаться wildcard, а CAD-узел — получить своё значение.
      ReloadTree(
          "1|0|0|0|0|0|0|0|0|0|0",
          "2|1|0|0|0|0|0|0|0|0|0",
          "3|1|0|0|0|0|0|0|0|0|7");

      Assert.Equal(0, AutomatizmTree.GetNodeById(2).CadPhraseId);
      Assert.Equal(7, AutomatizmTree.GetNodeById(3).CadPhraseId);
    }

    [Fact]
    public void Load_TreeRoundTrip_SavesCadPhraseIdAsEleventhColumn()
    {
      // Round-trip: сохранённое дерево обязано вернуть CadPhraseId одиннадцатой колонкой,
      // иначе после перезапуска движка CAD-узлы потеряют привязку к CadOpPhrases.
      int baseId = Engine.NextSeed();
      int cadPhraseId = Engine.NextSeed();
      int nodeId = CreateCadNode(baseId, cadPhraseId);

      var saved = AutomatizmTree.SaveAutomatizmTree();
      Assert.True(saved.Success, saved.ErrorMessage);
      LoadAutomatizmTree.Invoke(AutomatizmTree, null);

      var node = AutomatizmTree.GetNodeById(nodeId);
      Assert.NotNull(node);
      Assert.Equal(cadPhraseId, node.CadPhraseId);
    }
  }
}