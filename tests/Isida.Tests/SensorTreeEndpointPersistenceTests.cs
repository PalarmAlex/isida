using System;
using System.IO;
using ISIDA.Sensors;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Регресс-тесты Случая §2.4 ТЗ CadOps: потеря endpoint-ов при SensorTree.Load().
  /// <para>
  /// Диагноз: AddBranch(A,B) регистрирует B в _branches как endpoint; при последующем
  /// AddBranch(A,B,C) узел B остаётся endpoint'ом (концом ветки), но Load() восстанавливал
  /// _branches только из листьев (Children.Count == 0) — после перезагрузки B терял статус.
  /// Фикс: в формат строки дерева добавлен флаг endpoint (element|e внутри parts[1]).
  /// </para>
  /// Тест чистый (без живого движка): SensorTree работает с временным каталогом файлов.
  /// </summary>
  public sealed class SensorTreeEndpointPersistenceTests : IDisposable
  {
    private readonly string _tempDir;

    public SensorTreeEndpointPersistenceTests()
    {
      _tempDir = Path.Combine(Path.GetTempPath(), "isida_sensortree_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(_tempDir);
    }

    /// <summary>
    /// AddBranch(A,B); AddBranch(A,B,C); Save(); Load() — и B (промежуточный endpoint),
    /// и C (новый лист) должны остаться endpoint'ами. Без фикса B терял статус.
    /// </summary>
    [Fact]
    public void Load_RestoresIntermediateEndpoint_B_andLeaf_C()
    {
      const string treeName = "EndpointTree";

      var tree = new SensorTree<int, int>(treeName, _tempDir);
      int bId = tree.AddBranch(new[] { 1, 2 });   // ветка A->B, endpoint B
      int cId = tree.AddBranch(new[] { 1, 2, 3 }); // ветка A->B->C, endpoint C
      Assert.NotEqual(0, bId);
      Assert.NotEqual(0, cId);

      // До сохранения оба endpoint'ы видны.
      Assert.True(tree.IsBranchEndpoint(bId));
      Assert.True(tree.IsBranchEndpoint(cId));

      tree.Save();

      // Перезагрузка из файла: оба endpoint'а должны восстановиться.
      var reloaded = new SensorTree<int, int>(treeName, _tempDir);
      reloaded.Load();

      Assert.True(reloaded.IsBranchEndpoint(bId),
          "промежуточный endpoint B потерял статус после Load (регресс §2.4)");
      Assert.True(reloaded.IsBranchEndpoint(cId),
          "листовой endpoint C потерял статус после Load");
    }

    /// <summary>
    /// Обратная совместимость: файл старого формата (без флага |e) загружается,
    /// endpoint'ы восстанавливаются fallback-правилом по листьям.
    /// </summary>
    [Fact]
    public void Load_OldFormatWithoutFlag_FallsBackToLeafRule()
    {
      const string treeName = "OldFormatTree";
      string path = Path.Combine(_tempDir, treeName + ".dat");

      // Ручной файл старого формата: id|parentId|#|element (без |e).
      // Узлы: 1 (root child), 2 (лист под 1).
      File.WriteAllLines(path, new[]
      {
        "# id|parentId|#|element",
        "1|0|#|10",
        "2|1|#|20"
      });

      var tree = new SensorTree<int, int>(treeName, _tempDir);
      tree.Load();

      // Лист 2 — endpoint по fallback; узел 1 промежуточный, не endpoint.
      Assert.True(tree.IsBranchEndpoint(2));
      Assert.False(tree.IsBranchEndpoint(1));
    }

    /// <summary>
    /// Сохранение помечает флаг |e только у endpoint-ов; промежуточные узлы — без флага.
    /// </summary>
    [Fact]
    public void Save_MarksEndpointFlag_OnlyForBranchEndpoints()
    {
      const string treeName = "FlagTree";
      var tree = new SensorTree<int, int>(treeName, _tempDir);
      int bId = tree.AddBranch(new[] { 1, 2 });
      tree.AddBranch(new[] { 1, 2, 3 });
      tree.Save();

      string path = Path.Combine(_tempDir, treeName + ".dat");
      var lines = File.ReadAllLines(path);

      // Узел bId (промежуточный endpoint) должен иметь флаг |e.
      Assert.Contains(lines, l => l.StartsWith(bId + "|") && l.EndsWith("|e"));
    }

    public void Dispose()
    {
      try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }
  }
}