using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Xml;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ado
{
    /// <summary>
    /// <b>SqlHelper 族的四项补齐</b>（D140）真库自证：<c>ExecuteScalar&lt;T&gt;</c>、
    /// <see cref="CommandBehavior"/> 重载、per-call 命令超时、<c>ExecuteXmlReader</c> 的 OUT 回写。
    /// <para>
    /// 为什么这四项要真库跑：它们的价值全在「驱动层行为」——
    /// 强类型转换要看驱动返回的 CLR 类型（Oracle 的 <c>NUMBER</c> 回来是 <c>decimal</c>，
    /// 不是 <c>int</c>）、<c>SingleRow</c> 要看驱动是否真的提前收尾、
    /// 超时要看**这家驱动到底抛不抛**、OUT 回写要看「读器关闭前服务端到底给没给值」。
    /// 这些在文本层全是看不见的。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AdoHelperExtensionsTests
    {
        private const string Table = "smoke_helper";

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, Table);
        }

        private static string Ddl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE " + Rel(engine) + " ([id] int NOT NULL PRIMARY KEY,"
                        + " [name] nvarchar(20) NULL, [qty] decimal(18,2) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE " + Rel(engine) + " (`id` int NOT NULL PRIMARY KEY,"
                        + " `name` varchar(20) NULL, `qty` decimal(18,2) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"name\" VARCHAR2(20) NULL, \"qty\" NUMBER(18,2) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"name\" TEXT NULL, \"qty\" NUMERIC NOT NULL)";

                default:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"name\" varchar(20) NULL, \"qty\" numeric(18,2) NOT NULL)";
            }
        }

        private static string Col(DbEngine engine, string column)
        {
            return RealDbTargets.Quote(engine, column);
        }

        /// <summary>两行种子：id=1 有 name、id=2 的 name 为 NULL（钉 NULL 与空串的区别）。</summary>
        private static void WithTable(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Quietly(db, DropDdl(engine));
                db.Ado.ExecuteSql(Ddl(engine));

                try
                {
                    string t = Rel(engine);
                    db.Ado.ExecuteNonQuery("INSERT INTO " + t + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ", " + Col(engine, "qty") + ") VALUES (1, 'one', 10.50)");
                    db.Ado.ExecuteNonQuery("INSERT INTO " + t + " (" + Col(engine, "id") + ", "
                        + Col(engine, "name") + ", " + Col(engine, "qty") + ") VALUES (2, NULL, 20.25)");

                    body(db);
                }
                finally
                {
                    Quietly(db, DropDdl(engine));
                }
            }
        }

        /// <summary>
        /// 删表：<b>Oracle 没有 <c>DROP TABLE IF EXISTS</c></b>（那会报 ORA-00955 之外还有语法错），
        /// 必须用 PL/SQL 幂等块；其余四家方言支持 IF EXISTS。
        /// </summary>
        private static string DropDdl(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE " + Rel(engine).Replace("'", "''") + "';"
                    + " EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";
            }

            return "DROP TABLE IF EXISTS " + Rel(engine);
        }

        private static void Quietly(WaahDBLContext db, string sql)
        {
            try
            {
                db.Ado.ExecuteSql(sql);
            }
            catch
            {
                // 清理失败不影响结论。
            }
        }

        // ═══════════════ ① ExecuteScalar<T> ═══════════════

        /// <summary>
        /// <b>强类型标量：驱动给什么类型都能落到目标类型</b>。
        /// <para>
        /// 关键在 Oracle：<c>NUMBER</c> 回来是 <c>decimal</c>、<c>COUNT(*)</c> 也可能是 decimal，
        /// 直接 <c>(int)raw</c> 会 <c>InvalidCastException</c> —— 必须走 <c>CoerceScalar</c> 的转换。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteScalar泛型_强类型转换(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                // 整数：COUNT(*) 在各家回来可能是 int / long / decimal。
                Assert.Equal(2, db.Ado.ExecuteScalar<int>("SELECT COUNT(*) FROM " + Rel(engine)));
                Assert.Equal(2L, db.Ado.ExecuteScalar<long>("SELECT COUNT(*) FROM " + Rel(engine)));

                // 小数：decimal(18,2) → decimal。
                Assert.Equal(10.50m, db.Ado.ExecuteScalar<decimal>(
                    "SELECT " + Col(engine, "qty") + " FROM " + Rel(engine) + " WHERE " + Col(engine, "id") + " = 1"));

                // 字符串：原样。
                Assert.Equal("one", db.Ado.ExecuteScalar<string>(
                    "SELECT " + Col(engine, "name") + " FROM " + Rel(engine) + " WHERE " + Col(engine, "id") + " = 1"));

                // 带参数版本（确认参数没被泛型重载搞丢）。
                Assert.Equal("one", db.Ado.ExecuteScalar<string>(
                    "SELECT " + Col(engine, "name") + " FROM " + Rel(engine) + " WHERE " + Col(engine, "id") + " = @id",
                    ParameterSpec.Input("@id", 1, DbType.Int32)));
            });
        }

        /// <summary>
        /// <b>NULL 的两种去路</b>：目标可空 ⇒ 返回 null；目标非空 ⇒ <b>抛</b>。
        /// <para>
        /// 用「查不到行」造 NULL（<c>SELECT col WHERE id = 999</c>），比 <c>SELECT NULL</c> 更可移植
        /// （后者在 Oracle 要 <c>FROM dual</c>、还要 CAST 定类型）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteScalar泛型_NULL的去路(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                string missing = "SELECT " + Col(engine, "qty") + " FROM " + Rel(engine)
                    + " WHERE " + Col(engine, "id") + " = 999";

                // 可空目标 ⇒ null（不抛）。
                Assert.Null(db.Ado.ExecuteScalar<int?>(missing));
                Assert.Null(db.Ado.ExecuteScalar<string>(missing));

                // 非空值类型 ⇒ 守卫抛，而不是悄悄给一个 0。
                // Feature 与物化守卫共用 "Select"（同一个 OuterJoinNullGuard），文案里点名目标类型与两条出路。
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ado.ExecuteScalar<int>(missing); });

                Assert.Equal("Select", error.Feature);
                Assert.Contains("NULL 无法装进非空值类型", error.Message);
                Assert.Contains("ExecuteScalar<T>", error.Message);
            });
        }

        /// <summary>
        /// <b>与 <c>SqlScalar&lt;T&gt;</c> 值一致</b>：两个入口同语义（同一个 CoerceScalar + 同一个 NULL 守卫），
        /// 只是参数形态不同（一个吃 <c>ParameterSpec[]</c>、一个吃匿名对象）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteScalar泛型_与SqlScalar一致(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                string sql = "SELECT " + Col(engine, "qty") + " FROM " + Rel(engine)
                    + " WHERE " + Col(engine, "id") + " = @id";

                decimal viaSpec = db.Ado.ExecuteScalar<decimal>(sql, ParameterSpec.Input("@id", 2, DbType.Int32));
                decimal viaNamed = db.Ado.SqlScalar<decimal>(sql, new { id = 2 });

                Assert.Equal(viaNamed, viaSpec);
                Assert.Equal(20.25m, viaSpec);
            });
        }

        // ═══════════════ ② CommandBehavior ═══════════════

        /// <summary>
        /// <b><c>SingleRow</c>：四家驱动读到一行就收尾，<b>SQLite 忽略它</b></b>。
        /// <para>
        /// 真库实测（2026-11-06）：SQL Server / MySQL / PostgreSQL / Oracle 传
        /// <c>SingleRow</c> 后第二次 <c>Read()</c> 为 false；<b>Microsoft.Data.Sqlite 仍返回第二行</b>
        /// —— 与 <c>SchemaOnly</c> 的表现一致（同一个驱动不支持这两个 behavior）。
        /// 这是<b>驱动事实</b>，不是本库没把 behavior 传下去：<c>ExecuteReaderCore</c> 直接调
        /// <c>command.ExecuteReader(behavior)</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteReader_SingleRow_四家截断_SQLite忽略(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                using (DbDataReader reader = db.Ado.ExecuteReader(
                    CommandBehavior.SingleRow,
                    "SELECT " + Col(engine, "id") + " FROM " + Rel(engine) + " ORDER BY " + Col(engine, "id")))
                {
                    Assert.True(reader.Read());
                    Assert.Equal(1, Convert.ToInt32(reader.GetValue(0)));

                    // 表里有两行：四家收尾、SQLite 仍给第二行。
                    Assert.Equal(engine == DbEngine.Sqlite, reader.Read());
                }
            });
        }

        /// <summary>
        /// <b><c>SchemaOnly</c>：拿得到列结构、拿不到行</b>。
        /// <para>
        /// 用途是「探测表结构」——若实现忽略了 behavior，这里会读到 2 行，测试立刻红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteReader_SchemaOnly_只有结构没有行(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                using (DbDataReader reader = db.Ado.ExecuteReader(
                    CommandBehavior.SchemaOnly,
                    "SELECT " + Col(engine, "id") + ", " + Col(engine, "name")
                    + " FROM " + Rel(engine) + " ORDER BY " + Col(engine, "id")))
                {
                    Assert.Equal(2, reader.FieldCount);

                    // 同上：SQLite 驱动忽略 SchemaOnly，仍会读到行；其余四家只给结构。
                    Assert.Equal(engine == DbEngine.Sqlite, reader.Read());
                }
            });
        }

        /// <summary>
        /// <b><c>CloseConnection</c> 构建期拒绝</b>：连接归 Context 所有，读器关闭时关掉它会让
        /// 后续所有查询失败（且报错出现在下一次调用）。这里连 SQL 都不发 —— 守卫在 CreateCommand 之前。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteReader_CloseConnection_构建期拒绝(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.ExecuteReader(CommandBehavior.CloseConnection, "SELECT 1").Dispose();
                });

                Assert.Equal("ExecuteReader", error.Feature);
                Assert.Contains("CloseConnection", error.Message);

                // 拒绝之后连接仍可用（守卫没有副作用）。
                Assert.Equal(2, db.Ado.ExecuteScalar<int>("SELECT COUNT(*) FROM " + Rel(engine)));
            });
        }

        // ═══════════════ ③ per-call 命令超时 ═══════════════

        /// <summary>负数超时构建期抛（<c>0</c> 合法 = 不限），不发 SQL。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 命令超时_负数构建期抛(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                Assert.Throws<ArgumentOutOfRangeException>(delegate
                {
                    db.Ado.ExecuteScalar<int>("SELECT COUNT(*) FROM " + Rel(engine), -1);
                });
            });
        }

        /// <summary>
        /// <b>per-call 超时真的生效</b>（SQL Server 专用：它是唯一「超时=抛异常」的驱动）。
        /// <para>
        /// 断言两件事：① 抛；② <b>耗时明显小于语句本身</b>（<c>WAITFOR DELAY 5s</c> + 超时 1s，
        /// 若耗时接近 5s 说明超时参数根本没落到底层命令，只是「碰巧抛了别的错」）。
        /// </para>
        /// <para>
        /// 其余四家不测这条：<b>MySQL 的 CommandTimeout 只中断、不抛</b>（已有实测记录），
        /// Oracle / PG / SQLite 的超时语义各不相同，写「按方言断言」的用例只会变成脆测。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 命令超时_SQLServer超时抛且提前返回()
        {
            WithTable(DbEngine.SqlServer, delegate(WaahDBLContext db)
            {
                Stopwatch watch = Stopwatch.StartNew();
                Assert.ThrowsAny<Exception>(delegate
                {
                    db.Ado.ExecuteNonQuery("WAITFOR DELAY '00:00:05'", 1);
                });
                watch.Stop();

                // 5 秒的语句配 1 秒超时：给了 3 秒余量，仍必须明显小于 5 秒。
                Assert.True(watch.ElapsedMilliseconds < 3500,
                    "per-call 超时没生效：耗时 " + watch.ElapsedMilliseconds + " ms（语句本身 5s）");
            });
        }

        /// <summary>
        /// <b>给足超时就不该干扰正常语句</b>：同一个入口传 30 秒，语句照常跑完。
        /// <para>
        /// 防的是「实现成无条件覆盖成一个小值」——那会让所有语句莫名其妙超时。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 命令超时_给足时不干扰(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                Assert.Equal(2, db.Ado.ExecuteScalar<int>("SELECT COUNT(*) FROM " + Rel(engine), 30));
                Assert.Equal(1, db.Ado.ExecuteNonQuery("UPDATE " + Rel(engine) + " SET "
                    + Col(engine, "qty") + " = " + Col(engine, "qty") + " WHERE " + Col(engine, "id") + " = 1", 30));
            });
        }

        // ═══════════════ ④ ExecuteXmlReader 的 OUT 回写 ═══════════════

        /// <summary>
        /// <b>XML 读器的 OUT 参数在关闭后才回写</b>（SQL Server 专用，<c>FOR XML</c> 是它独有的）。
        /// <para>
        /// 修 D140 之前这里是<b>根本不回写</b>：<c>ExecuteXmlReader</c> 直接返回读器，
        /// 调用方读 OUT 永远拿到 <c>null</c>，而且看起来像「过程本来就没赋值」。
        /// </para>
        /// <para>
        /// 断言三段：① XML 内容读得出来；② <b>读器还开着时</b> OUT 仍是 null（证明没提前读）；
        /// ③ 关闭后 OUT 有值（证明回写挂在 Close/Dispose 上）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void ExecuteXmlReader_关闭后回写OUT参数()
        {
            const string procName = "waahdbltest.smoke_helper_xml";

            WithTable(DbEngine.SqlServer, delegate(WaahDBLContext db)
            {
                db.Ado.ExecuteSql("IF OBJECT_ID('" + procName + "', 'P') IS NOT NULL DROP PROCEDURE " + procName);
                db.Ado.ExecuteSql(
                    "CREATE PROCEDURE " + procName + " @tag nvarchar(20) OUTPUT AS "
                    + "BEGIN "
                    + "  SET @tag = N'after'; "
                    + "  SELECT [id], [name] FROM " + Rel(DbEngine.SqlServer) + " ORDER BY [id] FOR XML PATH('row'), ROOT('rows'); "
                    + "END");

                try
                {
                    ParameterSpec tag = ParameterSpec.Output("@tag", DbType.String, 20);

                    XmlReader reader = db.Ado.ExecuteXmlReader(CommandType.StoredProcedure, procName, tag);
                    try
                    {
                        // ① XML 内容能读（读器是流式的，不是空壳）。
                        // ⚠️ ExecuteXmlReader 返回的读器<b>初始未定位</b>：直接 ReadOuterXml 得到空串，
                        //    必须先 Read() 走到根节点（这是 SqlCommand.ExecuteXmlReader 的约定）。
                        Assert.True(reader.Read());
                        string xml = reader.ReadOuterXml();

                        Assert.False(string.IsNullOrEmpty(xml));
                        Assert.Contains("rows", xml);
                        Assert.Contains("one", xml);

                        // ② 读器还开着 ⇒ 还没到回写点。
                        Assert.Null(tag.Value);
                    }
                    finally
                    {
                        reader.Dispose();
                    }

                    // ③ 关闭后已回写。
                    Assert.Equal("after", tag.Value);
                }
                finally
                {
                    Quietly(db, "IF OBJECT_ID('" + procName + "', 'P') IS NOT NULL DROP PROCEDURE " + procName);
                }
            });
        }

        /// <summary>
        /// <b>没有 OUT 参数时不包裹饰器</b>：返回的读器行为不变（能读、能关），
        /// 且不留任何「关闭时才做点事」的隐藏状态。
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void ExecuteXmlReader_无OUT参数时照常可用()
        {
            WithTable(DbEngine.SqlServer, delegate(WaahDBLContext db)
            {
                using (XmlReader reader = db.Ado.ExecuteXmlReader(
                    "SELECT [id], [name] FROM " + Rel(DbEngine.SqlServer) + " ORDER BY [id] FOR XML PATH('row'), ROOT('rows')"))
                {
                    Assert.True(reader.Read());
                    string xml = reader.ReadOuterXml();

                    Assert.Contains("one", xml);
                    Assert.Contains("rows", xml);
                }

                // 读器关闭后同一 Context 仍可用（没有把连接/命令挂死）。
                Assert.Equal(2, db.Ado.ExecuteScalar<int>("SELECT COUNT(*) FROM " + Rel(DbEngine.SqlServer)));
            });
        }
    }
}
