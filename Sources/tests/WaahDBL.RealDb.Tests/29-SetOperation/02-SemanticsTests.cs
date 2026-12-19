using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.SetOperation
{
    /// <summary>
    /// 集合运算在真库上的<b>语义</b>验证：四种算子各自的结果、混合算子的优先级/括号、
    /// NULL 的比较语义、分页落点、空集、匿名类型物化。
    /// <para>
    /// <b>为什么需要这一组</b>：<c>16-SetOperationRenderingTests</c> 断言的是<b>SQL 文本</b>
    /// （关键字、括号位置），文本对不等于执行对 —— 前缀/后缀位置差一个词，五家可能都渲染成
    /// 同一段文本却只有部分引擎按预期求值。这里每个用例都<b>真的跑一遍</b>并断言行集。
    /// </para>
    /// <para>
    /// <b>数据</b>：用 <see cref="RealDbBusinessScratch"/> 的 <c>smoke_person</c>（12 行，
    /// <c>businessentityid</c> = 1..12，<c>title</c> 10 个 NULL / 2 个有值）。
    /// 所有期望值都能手算，见每条用例的注释。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SetOperationSemanticsTests
    {
        /// <summary>投影结果（只取一列，方便按 id 集合断言）。</summary>
        public sealed class IdRow
        {
            /// <summary>业务实体 id（1..12）。</summary>
            public int Id { get; set; }
        }

        /// <summary>两列类型，用于「列结构不一致」的校验用例。</summary>
        public sealed class TwoColumnRow
        {
            /// <summary>业务实体 id。</summary>
            public int Id { get; set; }

            /// <summary>名。</summary>
            public string Name { get; set; }
        }

        /// <summary>取 <c>businessentityid ∈ [from, to]</c> 的投影。闭包参数 ⇒ 参数化。</summary>
        private static IProjection<IdRow> Range(WaahDBLContext db, int from, int to)
        {
            return db.From<Person>()
                .Where(p => p.BusinessEntityId >= from && p.BusinessEntityId <= to)
                .Select(p => new IdRow { Id = p.BusinessEntityId });
        }

        private static int[] Ids(List<IdRow> rows)
        {
            return rows.Select(r => r.Id).OrderBy(x => x).ToArray();
        }

        private static void Seed(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
            }
        }

        /// <summary>
        /// 四种算子的基本语义。A = 1..6，B = 4..9：
        /// <list type="bullet">
        /// <item>UNION 去重 ⇒ 1..9 共 <b>9</b> 行；</item>
        /// <item>UNION ALL 不去重 ⇒ 6 + 6 = <b>12</b> 行；</item>
        /// <item>INTERSECT ⇒ 重叠段 <b>4,5,6</b>；</item>
        /// <item>EXCEPT ⇒ 只在左侧的 <b>1,2,3</b>（Oracle 渲染成 <c>MINUS</c>）。</item>
        /// </list>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 四种算子_基本语义(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<IdRow> a = Range(db, 1, 6);
                IProjection<IdRow> b = Range(db, 4, 9);

                Assert.Equal(9, a.Union(b).ToList().Count);
                Assert.Equal(12, a.UnionAll(b).ToList().Count);
                Assert.Equal(new[] { 4, 5, 6 }, Ids(a.Intersect(b).ToList()));
                Assert.Equal(new[] { 1, 2, 3 }, Ids(a.Except(b).ToList()));
            }
        }

        /// <summary>
        /// <b>混合算子的优先级</b>：<c>a.Union(b).Intersect(c)</c> 的树是 <c>((a∪b) ∩ c)</c>。
        /// <para>
        /// A = 1..6，B = 4..9，C = 7..12：
        /// <list type="bullet">
        /// <item>正确 <c>(A∪B) ∩ C</c> = 1..9 ∩ 7..12 = <b>7,8,9</b>（3 行）；</item>
        /// <item>若漏了括号、让数据库按「INTERSECT 比 UNION 紧」去解析，会变成
        /// <c>A ∪ (B ∩ C)</c> = 1..6 ∪ {7,8,9} = <b>1..9</b>（9 行）。</item>
        /// </list>
        /// 两者行数不同 ⇒ 这条能真正区分「括号补对了」与「靠数据库自己猜」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 混合算子_左侧交集_括号生效(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<IdRow> a = Range(db, 1, 6);
                IProjection<IdRow> b = Range(db, 4, 9);
                IProjection<IdRow> c = Range(db, 7, 12);

                Assert.Equal(new[] { 7, 8, 9 }, Ids(a.Union(b).Intersect(c).ToList()));
            }
        }

        /// <summary>
        /// <b>差集不满足结合律</b>：<c>a.Except(b.Except(c))</c> 必须保留右操作数的括号。
        /// <para>
        /// A = 1..9，B = 1..6，C = 1..3：
        /// <list type="bullet">
        /// <item>正确 <c>A − (B − C)</c> = 1..9 − {4,5,6} = <b>{1,2,3,7,8,9}</b>（6 行）；</item>
        /// <item>若被平铺成 <c>(A − B) − C</c> = {7,8,9} − {1,2,3} = <b>{7,8,9}</b>（3 行）。</item>
        /// </list>
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 差集右嵌套_不满足结合律_必须保留括号(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // ★ D165 之后这里能直接写成「叶 − 链」：IProjection.Except 新增了收 ISetQuery 的重载。
                //   此前右操作数是链时类型对不上，只能先人为把左边也凑成链（`Range(1,9).Union(Range(1,9))`）。
                ISetQuery<IdRow> nested = Range(db, 1, 6).Except(Range(db, 1, 3));

                // SQLite 的文法里没有 `( query_expression )` 这一档，表达不了「右操作数先结合」
                // ⇒ 构建期否决（D49），而不是产出一条一定跑不通的 SQL。
                if (engine == DbEngine.Sqlite)
                {
                    Assert.Throws<NotSupportedException>(() => Range(db, 1, 9).Except(nested));
                    return;
                }

                Assert.Equal(new[] { 1, 2, 3, 7, 8, 9 }, Ids(Range(db, 1, 9).Except(nested).ToList()));
            }
        }

        /// <summary>
        /// <b>NULL 在集合运算里「彼此相等」</b>（SQL 标准的 group-by 式比较，不是 <c>=</c> 的三值逻辑）。
        /// <para>
        /// <c>title</c> 有 10 个 NULL。两侧都取「title 为 NULL」：
        /// UNION 去重后 <b>10</b> 行；INTERSECT 应得 <b>10</b> 行（NULL 视为相同值，
        /// 若实现把 NULL 当「永不相等」，这里会是 <b>0</b>）；EXCEPT 应得 <b>0</b> 行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void NULL_在交集差集里视为相等(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<IdRow> left = NullTitleIds(db);
                IProjection<IdRow> right = NullTitleIds(db);

                List<IdRow> unionRows = left.Union(right).ToList();
                Assert.Equal(10, unionRows.Count);
                // 先把集合取成局部变量：直接写 `Assert.Equal(n, xs.ToList().Count)` 会触发
                // xUnit2013（不要在 Assert.Equal 里数集合大小），局部变量让「数多少行」回到普通整数断言。
                List<IdRow> intersectRows = left.Intersect(right).ToList();
                Assert.Equal(10, intersectRows.Count);

                List<IdRow> exceptRows = left.Except(right).ToList();
                Assert.Empty(exceptRows);
            }
        }

        private static IProjection<IdRow> NullTitleIds(WaahDBLContext db)
        {
            return db.From<Person>()
                .Where(p => p.Title == null)
                .Select(p => new IdRow { Id = p.BusinessEntityId });
        }

        /// <summary>
        /// 复合链结尾的分页：A∪B = 1..9 共 9 行。
        /// <c>Take(5)</c> ⇒ 5；<c>Take(0)</c> ⇒ 0（不是「无限制」）；
        /// <c>OrderBy + Skip(2) + Take(3)</c> ⇒ 3,4,5。
        /// <para>
        /// ★ <b><c>Skip</c> 不能单用</b>：五库的「从第 N 行取到结尾」形态无法收敛
        /// （SQL Server 的 <c>OFFSET</c> 必须配 <c>FETCH</c>、MySQL 要写 <c>LIMIT 18446744073709551615</c>
        /// 这种魔法数），所以库<b>显式否决</b>并指路。这条单独断言它抛，而不是把它当可用形态。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 复合链分页_可用形态与Skip单独使用被否决(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // ★ 每条断言都重新构造 compound：Skip/Take 是**就地修改并返回 this**，
                //   复用同一个变量会让后一次调用覆盖前一次的分页状态。
                List<IdRow> fiveRows = UnionOfFirstNine(db).OrderBy(r => new object[] { r.Id }).Take(5).ToList();
                Assert.Equal(5, fiveRows.Count);

                List<IdRow> zeroRows = UnionOfFirstNine(db).OrderBy(r => new object[] { r.Id }).Take(0).ToList();
                Assert.Empty(zeroRows);

                Assert.Equal(
                    new[] { 3, 4, 5 },
                    Ids(UnionOfFirstNine(db).OrderBy(r => new object[] { r.Id }).Skip(2).Take(3).ToList()));

                // Page(2, 3) ≡ Skip(3).Take(3) —— 1..9 跳过 3 行取 3 行 ⇒ 4,5,6。
                // ★ 这条同时证明 Page 在 ISetQuery 接口上可达（此前只写在 internal 实现类上）。
                Assert.Equal(
                    new[] { 4, 5, 6 },
                    Ids(UnionOfFirstNine(db).OrderBy(r => new object[] { r.Id }).Page(2, 3).ToList()));

                // ★ 跨库分歧（当前是「显式否决」而非静默错值）：
                //   不带 ORDER BY 的分页，SQL Server 的 OFFSET/FETCH 语法上要求 ORDER BY 同行，
                //   于是抛；其余四家用 LIMIT 可以直接跑。
                if (engine == DbEngine.SqlServer)
                {
                    NotSupportedException noOrder = Assert.Throws<NotSupportedException>(
                        () => UnionOfFirstNine(db).Take(5).ToList());
                    Assert.Contains("OrderBy", noOrder.Message, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    Assert.Equal(5, UnionOfFirstNine(db).Take(5).ToList().Count);
                }

                // Skip 单用：五家一律显式否决（「从第 N 行取到结尾」的形态无法收敛）。
                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    () => UnionOfFirstNine(db).Skip(2).ToList());
                Assert.Contains("Skip", error.Message, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static ISetQuery<IdRow> UnionOfFirstNine(WaahDBLContext db)
        {
            return Range(db, 1, 6).Union(Range(db, 4, 9));
        }

        /// <summary>
        /// 空集参与集合运算：空∪空 = 0；空∪非空 = 6；自己减自己 = 0。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 空集参与集合运算(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                List<IdRow> disjoint = Range(db, 100, 200).Union(Range(db, 300, 400)).ToList();
                Assert.Empty(disjoint);

                List<IdRow> merged = Range(db, 100, 200).Union(Range(db, 1, 6)).ToList();
                Assert.Equal(6, merged.Count);
                List<IdRow> selfExcept = Range(db, 1, 6).Except(Range(db, 1, 6)).ToList();
                Assert.Empty(selfExcept);
            }
        }

        /// <summary>
        /// 三成员链与 <c>UNION</c>/<c>UNION ALL</c> 混用（这两者是<b>不同族</b>，平铺时不能互相吞掉）。
        /// <para>
        /// A = 1..4（4 行），B = 3..7（5 行），C = 6..9（4 行）：
        /// <list type="bullet">
        /// <item><c>A ∪ B ∪ C</c> ⇒ 1..9 = <b>9</b> 行；</item>
        /// <item><c>(A ∪ALL B) ∪ C</c> ⇒ 先 9 行（3、4 重复），再与 C 去重 ⇒ 1..9 = <b>9</b> 行；</item>
        /// <item><c>(A ∪ B) ∪ALL C</c> ⇒ 7 + 4 = <b>11</b> 行（A∪B 已去重，C 整段追加）。</item>
        /// </list>
        /// 第三条尤其关键：若把 <c>UNION ALL</c> 当成 <c>UNION</c> 平铺（或反过来），行数会变。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 三成员链与UNION_ALL混用(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                IProjection<IdRow> a = Range(db, 1, 4);
                IProjection<IdRow> b = Range(db, 3, 7);
                IProjection<IdRow> c = Range(db, 6, 9);

                Assert.Equal(9, a.Union(b).Union(c).ToList().Count);
                Assert.Equal(9, a.UnionAll(b).Union(c).ToList().Count);
                Assert.Equal(11, a.Union(b).UnionAll(c).ToList().Count);
            }
        }

        /// <summary>
        /// 集合运算结果上<b>再投影一层</b>（D165）：<c>A ∪ B</c> 的 1..9 再投影成新的结果行。
        /// <para>
        /// 产物是 <c>SELECT … FROM (A UNION B) AS "sq"</c> —— 派生表是语义必需：
        /// compound 没有表别名空间，投影要引用「结果列」就只能包一层。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 集合运算结果再投影_物化正确(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                List<IdRow> rows = Range(db, 1, 6)
                    .Union(Range(db, 4, 9))
                    .Select(x => new IdRow { Id = x.Id })
                    .ToList();

                Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, Ids(rows));
            }
        }

        /// <summary>
        /// 匿名类型投影的集合运算：物化走「构造参数按列序」（P0-a），不能落进标量分支。
        /// A = 1..6，B = 4..9 ⇒ UNION 去重 9 行，且 id 互不重复。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 匿名类型投影_物化按列序(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                var a = db.From<Person>()
                    .Where(p => p.BusinessEntityId >= 1 && p.BusinessEntityId <= 6)
                    .Select(p => new { p.BusinessEntityId });

                var b = db.From<Person>()
                    .Where(p => p.BusinessEntityId >= 4 && p.BusinessEntityId <= 9)
                    .Select(p => new { p.BusinessEntityId });

                List<int> ids = a.Union(b).ToList()
                    .Select(r => r.BusinessEntityId)
                    .OrderBy(x => x)
                    .ToList();

                Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, ids);
            }
        }

        /// <summary>
        /// <b>复合 op 复合</b>那条边（<c>ISetQuery × ISetQuery</c>）：
        /// s1 = 1..9，s2 = {1,2,3} ∪ {7..12} ⇒ s1 ∩ s2 = 7,8,9。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 复合链之间再做集合运算(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                ISetQuery<IdRow> s1 = Range(db, 1, 6).Union(Range(db, 4, 9));   // 1..9
                ISetQuery<IdRow> s2 = Range(db, 7, 12).Union(Range(db, 1, 3));  // {1,2,3} ∪ {7..12}

                // 链 × 链做 INTERSECT，两侧都是 UNION ⇒ 需要显式分组；SQLite 没有括号档 ⇒ 构建期否决。
                if (engine == DbEngine.Sqlite)
                {
                    Assert.Throws<NotSupportedException>(() => s1.Intersect(s2));
                    return;
                }

                // 交集 = {1,2,3} ∪ {7,8,9} —— 手算：s2 里落在 1..9 的只有这两段。
                Assert.Equal(new[] { 1, 2, 3, 7, 8, 9 }, Ids(s1.Intersect(s2).ToList()));
            }
        }

        /// <summary>
        /// <b>列结构校验的两条边必须一致</b>：<c>CombineProjection</c>（复合 op 叶）有
        /// <c>SetOperationColumnGuard</c>，而 <c>Combine</c>（复合 op 复合）当前没有 ——
        /// 两边列数不同（2 列 vs 1 列）时应该<b>构建期</b>抛，而不是渲染出坏 SQL 等数据库报错。
        /// <para>
        /// 这条用例断言的是「构建期抛出」，若通过说明 <c>Combine</c> 也已补上校验；
        /// 若不抛则说明缺口仍在（数据库会在执行时报列数不匹配）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 复合链之间列结构不一致_应构建期否决(DbEngine engine)
        {
            Seed(engine);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                ISetQuery<TwoColumnRow> twoColumns = db.From<Person>()
                    .Where(p => p.BusinessEntityId <= 3)
                    .Select(p => new TwoColumnRow { Id = p.BusinessEntityId, Name = p.FirstName })
                    .Union(db.From<Person>()
                        .Where(p => p.BusinessEntityId <= 3)
                        .Select(p => new TwoColumnRow { Id = p.BusinessEntityId, Name = p.FirstName }));

                ISetQuery<TwoColumnRow> oneColumn = db.From<Person>()
                    .Where(p => p.BusinessEntityId <= 3)
                    .Select(p => new TwoColumnRow { Id = p.BusinessEntityId })
                    .Union(db.From<Person>()
                        .Where(p => p.BusinessEntityId <= 3)
                        .Select(p => new TwoColumnRow { Id = p.BusinessEntityId }));

                Assert.Throws<NotSupportedException>(() => twoColumns.Union(oneColumn));
            }
        }
    }
}
