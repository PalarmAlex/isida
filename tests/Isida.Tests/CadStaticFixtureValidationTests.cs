using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Этап 0 ТЗ velum_tz_cadops_replay.md: валидатор статического тестового лога
  /// <c>CadFixtures\cad_session_static.jsonl</c> по контракту DSL эскиза (§3.3).
  /// <para>
  /// Гейт Этапа 0 (§6.1): контракт не содержит «доопределить потом» по ключевым полям —
  /// тест трассирует точки → сегменты → ограничения → размеры и проверяет замкнутость
  /// каждого контура (связный граф, единственность цикла, каждая точка степени 2).
  /// Лог — эталон для Слоя 2 (логгер) и Слоя 4 (реплей): их парсеры обязаны принять
  /// именно этот файл.
  /// </para>
  /// </summary>
  public sealed class CadStaticFixtureValidationTests
  {
    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "CadFixtures", "cad_session_static.jsonl");

    /// <summary>Словарь токенов CadOps (§2.2) — единый контракт с Velum.</summary>
    private static readonly string[] CadTokenCatalog =
    {
      "cad.sketch.create",
      "cad.feature.extrude",
      "cad.feature.cut",
      "cad.plane.front",
      "cad.plane.top",
      "cad.plane.right",
      "cad.dir.normal",
      "cad.dir.opposite"
    };

    private static List<JObject> ReadRecords()
    {
      Assert.True(File.Exists(FixturePath), "статический лог не скопирован в выходной каталог");
      var records = new List<JObject>();
      foreach (var line in File.ReadAllLines(FixturePath))
      {
        if (string.IsNullOrWhiteSpace(line)) continue;
        records.Add(JObject.Parse(line));
      }
      return records;
    }

    [Fact]
    public void FirstRecord_IsSessionHeader_WithFormatAndSession()
    {
      var records = ReadRecords();
      var header = records[0];

      Assert.Equal("session_header", (string)header["type"]);
      Assert.Equal("velum.cadlog/1.0", (string)header["format"]);
      var session = header["session"] as JObject;
      Assert.NotNull(session);
      Assert.False(string.IsNullOrWhiteSpace((string)session["id"]));
      Assert.False(string.IsNullOrWhiteSpace((string)session["template"]));
      // До завершения сессии imageId отсутствует (§3.1).
      Assert.Null(session["imageId"]);
    }

    [Fact]
    public void OpRecords_HaveExplicitType_SeqAndStableIds()
    {
      var records = ReadRecords();
      var ops = records.Skip(1).ToList();

      Assert.NotEmpty(ops);
      int expectedSeq = 1;
      var ids = new HashSet<string>();
      foreach (var op in ops)
      {
        // Явное поле type (§3.2): парсер различает записи по нему, а не по наличию op.
        Assert.Equal("op", (string)op["type"]);
        Assert.Equal(expectedSeq++, (int)op["seq"]);

        string id = (string)op["id"];
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.True(ids.Add(id), $"дубликат стабильного ID '{id}'");

        string src = (string)op["src"];
        Assert.True(src == "agent" || src == "human", $"неизвестный src '{src}'");
      }
    }

    [Fact]
    public void SketchRecords_FollowDslContract_PointsSegmentsConstraintsDimensions()
    {
      var ops = ReadRecords().Skip(1).ToList();
      var sketches = ops
          .Where(o => (string)o["op"] == "sketch.create")
          .ToList();

      Assert.Equal(2, sketches.Count); // прямоугольник 40×25 + контур выреза

      foreach (var op in sketches)
      {
        var sketch = op["sketch"] as JObject;
        Assert.NotNull(sketch);
        Assert.Equal((string)op["id"], (string)sketch["id"]);

        // Плоскость — из контракта §3.3 (MVP: только named planes).
        string plane = (string)sketch["plane"];
        Assert.Contains(plane, new[] { "front", "top", "right" });
        Assert.Equal(plane, (string)op["plane"]);

        var points = (sketch["points"] as JArray).ToObject<List<JObject>>();
        var segments = (sketch["segments"] as JArray).ToObject<List<JObject>>();
        var constraints = (sketch["constraints"] as JArray).ToObject<List<JObject>>();
        var dimensions = (sketch["dimensions"] as JArray).ToObject<List<JObject>>();

        Assert.NotEmpty(points);
        Assert.NotEmpty(segments);
        Assert.NotEmpty(constraints);
        Assert.NotEmpty(dimensions);

        // Точки: первоклассные сущности с уникальными ref и парой xy (мм).
        var pointRefs = new HashSet<string>();
        foreach (var p in points)
        {
          string pr = (string)p["ref"];
          Assert.False(string.IsNullOrWhiteSpace(pr));
          Assert.True(pointRefs.Add(pr), $"дубликат ref точки '{pr}'");
          var xy = p["xy"] as JArray;
          Assert.NotNull(xy);
          Assert.Equal(2, xy.Count);
        }

        // Сегменты: только отрезки (MVP), ссылаются на существующие точки.
        foreach (var s in segments)
        {
          Assert.Equal("line", (string)s["kind"]);
          Assert.True(pointRefs.Contains((string)s["start"]),
              $"сегмент ссылается на несуществующую точку {(string)s["start"]}");
          Assert.True(pointRefs.Contains((string)s["end"]),
              $"сегмент ссылается на несуществующую точку {(string)s["end"]}");
        }

        // Ограничения: MVP-подмножество (horizontal/vertical), сущности — сегменты.
        var segmentRefs = segments.Select(s => (string)s["ref"]).ToHashSet();
        foreach (var c in constraints)
        {
          string kind = (string)c["kind"];
          Assert.True(kind == "horizontal" || kind == "vertical", $"ограничение '{kind}' вне MVP");
          foreach (var entity in (c["entities"] as JArray))
            Assert.True(segmentRefs.Contains((string)entity),
                $"ограничение ссылается на несуществующий сегмент {(string)entity}");
        }

        // Размеры: линейные (length/point-point distance), expr — строка/ссылка, не сырое число.
        foreach (var d in dimensions)
        {
          string kind = (string)d["kind"];
          Assert.True(kind == "length" || kind == "distance", $"размер '{kind}' вне MVP");
          var expr = d["expr"];
          Assert.NotNull(expr);
          Assert.False(string.IsNullOrWhiteSpace(expr.ToString()));
        }
      }
    }

    [Fact]
    public void SketchContours_AreClosed_SingleCycle_EachPointDegree2()
    {
      // Контракт замкнутости (§3.3): граф точек/сегментов образует единственный цикл —
      // связный, каждая точка степени 2. Нарушение = ошибка этапа, а не «тихий» отказ решателя.
      var ops = ReadRecords().Skip(1).ToList();
      foreach (var op in ops.Where(o => (string)o["op"] == "sketch.create"))
      {
        var sketch = op["sketch"] as JObject;
        var points = (sketch["points"] as JArray).ToObject<List<JObject>>();
        var segments = (sketch["segments"] as JArray).ToObject<List<JObject>>();

        var degree = points.ToDictionary(p => (string)p["ref"], _ => 0);
        foreach (var s in segments)
        {
          degree[(string)s["start"]]++;
          degree[(string)s["end"]]++;
        }

        // Каждая точка степени 2 (иначе контур разомкнут или есть ветвление).
        Assert.All(degree.Values, d => Assert.Equal(2, d));

        // Единственность цикла: обход от произвольной точки возвращает в начало,
        // посетив ВСЕ точки ровно один раз. Сегменты ориентированы произвольно —
        // строим неориентированный граф.
        string start = points[0]["ref"].ToString();
        var adjacency = new Dictionary<string, List<string>>();
        foreach (var p in points) adjacency[(string)p["ref"]] = new List<string>();
        foreach (var s in segments)
        {
          adjacency[(string)s["start"]].Add((string)s["end"]);
          adjacency[(string)s["end"]].Add((string)s["start"]);
        }

        var visited = new HashSet<string>();
        string current = start;
        string previous = null;
        int guard = 0;
        // Ровно points.Count шагов: при замкнутом цикле последний шаг возвращает в start.
        while (guard++ < points.Count)
        {
          visited.Add(current);
          string next = adjacency[current].FirstOrDefault(n => n != previous);
          if (next == null) break;
          previous = current;
          current = next;
        }

        Assert.Equal(points.Count, visited.Count);
        Assert.Equal(start, current);
      }
    }

    [Fact]
    public void FeatureRecords_ReferenceExistingSketches_AndUseContractDirections()
    {
      var ops = ReadRecords().Skip(1).ToList();
      var sketchIds = ops
          .Where(o => (string)o["op"] == "sketch.create")
          .Select(o => (string)o["id"])
          .ToHashSet();

      foreach (var op in ops.Where(o =>
          (string)o["op"] == "feature.extrude" || (string)o["op"] == "feature.cut"))
      {
        // Ссылка внутри лога — только по своим ID (§3.2).
        Assert.True(sketchIds.Contains((string)op["from"]),
            $"операция {(string)op["id"]} ссылается на несуществующий эскиз {(string)op["from"]}");

        // Направление — из контракта (§2.2): normal | opposite.
        Assert.Contains((string)op["dir"], new[] { "normal", "opposite" });

        // Глубина — в expr (строка/ссылка на переменную), не сырое число вне expr.
        var depth = op["depth"] as JObject;
        Assert.NotNull(depth);
        Assert.False(string.IsNullOrWhiteSpace((string)depth["expr"]));
      }
    }

    [Fact]
    public void Tokenization_Contract_OpsMapToCatalogTokens_WithoutNumbers()
    {
      // Контракт токенизации (§3.5): op → токены из словаря §2.2; числа и ссылки не входят.
      var ops = ReadRecords().Skip(1).ToList();
      foreach (var op in ops)
      {
        string opName = (string)op["op"];
        var tokens = new List<string>();

        switch (opName)
        {
          case "sketch.create":
            tokens.Add("cad.sketch.create");
            tokens.Add("cad.plane." + (string)op["plane"]);
            break;
          case "feature.extrude":
            tokens.Add("cad.feature.extrude");
            tokens.Add("cad.dir." + (string)op["dir"]);
            break;
          case "feature.cut":
            tokens.Add("cad.feature.cut");
            tokens.Add("cad.dir." + (string)op["dir"]);
            break;
          default:
            Assert.True(false, $"неизвестная операция '{opName}' вне MVP");
            break;
        }

        Assert.NotEmpty(tokens);
        Assert.All(tokens, t => Assert.Contains(t, CadTokenCatalog));
      }
    }
  }
}