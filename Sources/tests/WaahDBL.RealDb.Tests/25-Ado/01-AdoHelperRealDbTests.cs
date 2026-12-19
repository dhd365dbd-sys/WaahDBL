using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Text;
using System.Xml;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ado
{
    /// <summary>
    /// <c>db.Ado</c> 的 Microsoft SqlHelper 风格方法族 —— <b>真库</b>验证（主计划 §5.6）。
    /// <para>
    /// 这组的价值不在"能不能跑"，而在<b>DataSet 那条链路真的通</b>：
    /// <c>FillDataset</c>（读）→ 本地改 → <c>UpdateDataset</c>（写回）。
    /// 这条链路的每一环都能在假连接上"看起来对"，只有真库能证明
    /// 「<c>Added</c>/<c>Modified</c>/<c>Deleted</c> 三种行状态各自绑对了参数、其中 Deleted 用的是 <b>原值</b>」。
    /// </para>
    /// <para>
    /// 表名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例靠这个前缀排除瞬态表。
    /// </para>
    /// </summary>
    public class AdoHelperRealDbTests
    {
        private const string TableName = "smoke_ado";

        /// <summary>建表 → 跑用例 → 删表（删表在 finally，用例失败也不留垃圾）。</summary>
        private static void WithTable(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    // 前置：两行种子（Id 1/2），后面所有断言都建立在这两行上。
                    db.Ado.ExecuteNonQuery(
                        CommandType.Text,
                        "INSERT INTO " + Ref(engine) + " (" + Col(engine, "id") + ", " + Col(engine, "name")
                        + ", " + Col(engine, "qty") + ") VALUES (@id, @name, @qty)",
                        new ParameterSpec("@id", 1, DbType.Int32, null, null, null),
                        new ParameterSpec("@name", "one", DbType.String, 20, null, null),
                        new ParameterSpec("@qty", 10m, DbType.Decimal, null, null, null));

                    db.Ado.ExecuteNonQuery(
                        CommandType.Text,
                        "INSERT INTO " + Ref(engine) + " (" + Col(engine, "id") + ", " + Col(engine, "name")
                        + ", " + Col(engine, "qty") + ") VALUES (@id, @name, @qty)",
                        new ParameterSpec("@id", 2, DbType.Int32, null, null, null),
                        new ParameterSpec("@name", "two", DbType.String, 20, null, null),
                        new ParameterSpec("@qty", 20m, DbType.Decimal, null, null, null));

                    Assert.Equal(2L, db.Ado.SqlScalar<long>("SELECT COUNT(*) FROM " + Ref(engine)));

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        // ───────────────────────────── 读 ─────────────────────────────

        /// <summary>
        /// <b><c>ExecuteDataTable</c></b>：列名与值都正确（列名大小写随库，按忽略大小写比较）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteDataTable_列与值(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                DataTable table = db.Ado.ExecuteDataTable(
                    "SELECT " + Col(engine, "id") + ", " + Col(engine, "name") + ", " + Col(engine, "qty")
                    + " FROM " + Ref(engine) + " ORDER BY " + Col(engine, "id"));

                Assert.Equal(3, table.Columns.Count);
                Assert.Equal("Table", table.TableName);
                Assert.Equal(2, table.Rows.Count);

                // 逐行逐列验值 —— 只数行数抓不到「列错位」。
                Assert.Equal(1, Convert.ToInt32(table.Rows[0]["id"]));
                Assert.Equal("one", Convert.ToString(table.Rows[0]["name"]));
                Assert.Equal(10m, Convert.ToDecimal(table.Rows[0]["qty"]));

                Assert.Equal(2, Convert.ToInt32(table.Rows[1]["id"]));
                Assert.Equal("two", Convert.ToString(table.Rows[1]["name"]));
                Assert.Equal(20m, Convert.ToDecimal(table.Rows[1]["qty"]));
            });
        }

        /// <summary>
        /// <b><c>ExecuteScalar</c> 返回裸 <c>object</c></b>：NULL 归一成 <c>null</c>（不是 <see cref="DBNull"/>）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteScalar_裸object与NULL(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                object count = db.Ado.ExecuteScalar("SELECT COUNT(*) FROM " + Ref(engine));
                Assert.Equal(2, Convert.ToInt32(count));

                // 无行可返回 ⇒ 驱动给 DBNull 或 null，本方法统一成 null。
                object missing = db.Ado.ExecuteScalar(
                    "SELECT " + Col(engine, "qty") + " FROM " + Ref(engine) + " WHERE " + Col(engine, "id") + " = @id",
                    new ParameterSpec("@id", 999, DbType.Int32, null, null, null));

                Assert.Null(missing);
            });
        }

        /// <summary>
        /// <b><c>ExecuteScalarRaw</c> 保留驱动原值</b>：<b>没有行 ⇒ <c>null</c></b>；
        /// <b>首列是 NULL ⇒ <see cref="DBNull"/></b>（P37）。
        /// <para>
        /// 这两种情况在 <c>ExecuteScalar</c> 里被折成同一个 <c>null</c>，而业务上常是两种含义
        /// （「不存在」vs「存在但为空」）。
        /// </para>
        /// <para>
        /// 构造方式：<b>聚合函数在空集上一定返回一行 NULL</b> ——
        /// <c>SELECT MAX(qty) ... WHERE id = 999</c>。五个方言语义一致，且不需要依赖
        /// 各家的 NULL 字面量写法（<c>NULL</c> / <c>CAST(NULL AS ...)</c> 之类）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteScalarRaw_区分无行与NULL(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                string filter = " WHERE " + Col(engine, "id") + " = 999";
                string from = " FROM " + Ref(engine) + filter;

                // ① 没有行 → 驱动给 null，原样透出
                Assert.Null(db.Ado.ExecuteScalarRaw("SELECT " + Col(engine, "qty") + from));

                // ② 有一行但值是 NULL → DBNull.Value
                Assert.Same(DBNull.Value, db.Ado.ExecuteScalarRaw(
                    "SELECT MAX(" + Col(engine, "qty") + ")" + from));

                // ③ 对照：ExecuteScalar 把两者折成同一个 null（那是它的文档契约，不是缺陷）
                Assert.Null(db.Ado.ExecuteScalar("SELECT MAX(" + Col(engine, "qty") + ")" + from));
                Assert.Null(db.Ado.ExecuteScalar("SELECT " + Col(engine, "qty") + from));
            });
        }

        /// <summary>
        /// <b><c>ExecuteReader</c> 流式读</b>：读完后同一 Context 还能继续查询。
        /// <para>
        /// 这条盯的是「读器有没有被正确关闭」：单连接下，读器没关会让下一条命令直接失败
        /// （SQL Server 报 “There is already an open DataReader…”，其余库表现各异）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteReader_读完后连接仍可用(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                List<string> names = new List<string>();

                using (DbDataReader reader = db.Ado.ExecuteReader(
                    "SELECT " + Col(engine, "id") + ", " + Col(engine, "name")
                    + " FROM " + Ref(engine) + " ORDER BY " + Col(engine, "id")))
                {
                    while (reader.Read())
                    {
                        names.Add(reader.GetInt32(0) + ":" + reader.GetString(1));
                    }
                }

                Assert.Equal("1:one,2:two", string.Join(",", names.ToArray()));

                // ★ 关键：读器关闭之后必须还能查（证明没有把连接占死）。
                Assert.Equal(2L, db.Ado.SqlScalar<long>("SELECT COUNT(*) FROM " + Ref(engine)));
            });
        }

        /// <summary>
        /// <b><c>ExecuteDataset</c> 多结果集</b>：一条命令返回两组数据 → 两张表，表名按位置生成。
        /// <para>
        /// Oracle 单独处理：它<b>不允许一条命令里写多条语句</b>（实测 ORA-00933），
        /// 所以「多结果集」在 Oracle 上根本不存在 —— 这里把这条方言事实钉住，
        /// 将来 Oracle 若支持了，这条用例会红，提醒回来改成正向断言。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteDataset_多结果集(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                string sql = "SELECT " + Col(engine, "id") + " FROM " + Ref(engine) + " WHERE " + Col(engine, "id") + " = 1;"
                    + " SELECT " + Col(engine, "id") + " FROM " + Ref(engine) + " WHERE " + Col(engine, "id") + " = 2";

                if (engine == DbEngine.Oracle)
                {
                    Assert.ThrowsAny<Exception>(delegate { db.Ado.ExecuteDataset(sql); });
                    return;
                }

                DataSet dataSet = db.Ado.ExecuteDataset(sql);

                Assert.Equal(2, dataSet.Tables.Count);
                Assert.Equal("Table", dataSet.Tables[0].TableName);
                Assert.Equal("Table1", dataSet.Tables[1].TableName);

                // ★ 逐表验值：只断表数抓不到「两个结果集都进了第一张表」这种错。
                Assert.Equal(1, Convert.ToInt32(dataSet.Tables[0].Rows[0]["id"]));
                Assert.Equal(2, Convert.ToInt32(dataSet.Tables[1].Rows[0]["id"]));
            });
        }

        /// <summary>
        /// <b><c>FillDataset</c></b>：按给定表名填充；再次 Fill 同名表是<b>合并</b>而不是覆盖。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void FillDataset_命名表且再次填充是合并(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                DataSet dataSet = new DataSet();

                db.Ado.FillDataset(
                    dataSet, new string[] { "ado" }, CommandType.Text,
                    "SELECT " + Col(engine, "id") + ", " + Col(engine, "name") + ", " + Col(engine, "qty")
                    + " FROM " + Ref(engine) + " WHERE " + Col(engine, "id") + " = 1");

                Assert.Single(dataSet.Tables);
                Assert.Equal("ado", dataSet.Tables[0].TableName);
                Assert.Equal(1, dataSet.Tables[0].Rows.Count);

                // 再 Fill 一行（同表名）⇒ 合并成两行，而不是把第一张表替换掉。
                db.Ado.FillDataset(
                    dataSet, new string[] { "ado" }, CommandType.Text,
                    "SELECT " + Col(engine, "id") + ", " + Col(engine, "name") + ", " + Col(engine, "qty")
                    + " FROM " + Ref(engine) + " WHERE " + Col(engine, "id") + " = 2");

                Assert.Single(dataSet.Tables);
                Assert.Equal(2, dataSet.Tables[0].Rows.Count);
                Assert.Equal("one", Convert.ToString(dataSet.Tables[0].Rows[0]["name"]));
                Assert.Equal("two", Convert.ToString(dataSet.Tables[0].Rows[1]["name"]));
            });
        }

        // ───────────────────────────── 写回 ─────────────────────────────

        /// <summary>
        /// <b><c>FillDataset</c> → 本地改 → <c>UpdateDataset</c> 回写</b>：增 / 改 / 删三种行状态全覆盖。
        /// <para>
        /// 断言必须落在<b>库里的最终数据</b>上，不能只看返回值：返回 3 只说明"执行了三条命令"，
        /// 说明不了"改对了行"。尤其是删除 —— 若 <c>Deleted</c> 行的参数取了 Current（取不到，
        /// 驱动会给 NULL/旧值），WHERE 就匹配不上，删除静默失效而返回值仍是 0。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void UpdateDataset_增改删一轮回写(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                DataSet dataSet = new DataSet();
                db.Ado.FillDataset(
                    dataSet, new string[] { "ado" }, CommandType.Text,
                    "SELECT " + Col(engine, "id") + ", " + Col(engine, "name") + ", " + Col(engine, "qty")
                    + " FROM " + Ref(engine) + " ORDER BY " + Col(engine, "id"));

                DataTable table = dataSet.Tables["ado"];
                Assert.Equal(2, table.Rows.Count);

                // ① 改：第一行
                table.Rows[0]["name"] = "changed";

                // ② 删：第二行（Delete 之后 Current 版本不可读，只剩 Original —— 正是要验的路径）
                table.Rows[1].Delete();

                // ③ 增：第三行
                table.Rows.Add(99, "new", 5m);

                using (DbCommand insert = db.Ado.CreateCommand(
                    "INSERT INTO " + Ref(engine) + " (" + Col(engine, "id") + ", " + Col(engine, "name")
                        + ", " + Col(engine, "qty") + ") VALUES (@id, @name, @qty)",
                    new ParameterSpec("@id", null, DbType.Int32, null, null, null),
                    new ParameterSpec("@name", null, DbType.String, 20, null, null),
                    new ParameterSpec("@qty", null, DbType.Decimal, null, null, null)))
                using (DbCommand delete = db.Ado.CreateCommand(
                    "DELETE FROM " + Ref(engine) + " WHERE " + Col(engine, "id") + " = @id",
                    new ParameterSpec("@id", null, DbType.Int32, null, null, null)))
                using (DbCommand update = db.Ado.CreateCommand(
                    "UPDATE " + Ref(engine) + " SET " + Col(engine, "name") + " = @name, " + Col(engine, "qty") + " = @qty"
                        + " WHERE " + Col(engine, "id") + " = @id",
                    new ParameterSpec("@name", null, DbType.String, 20, null, null),
                    new ParameterSpec("@qty", null, DbType.Decimal, null, null, null),
                    new ParameterSpec("@id", null, DbType.Int32, null, null, null)))
                {
                    // UPDATE 的 WHERE 要用<b>原值</b>（如果改的是主键，这里必须是旧值）。
                    update.Parameters[2].SourceVersion = DataRowVersion.Original;

                    int affected = db.Ado.UpdateDataset(insert, delete, update, dataSet, "ado");
                    Assert.Equal(3, affected);
                }

                // ★ 库里的最终状态：两行 —— Id 1 改过、Id 2 删掉、Id 99 新增。
                //   金额单独按数值比：decimal 拼成字符串会带 "10.000000" 的尾巴（踩过三次了）。
                List<string> actual = db.Ado.SqlQuery<string>(
                    "SELECT " + Col(engine, "id") + ", " + Col(engine, "name")
                    + " FROM " + Ref(engine) + " ORDER BY " + Col(engine, "id"),
                    null,
                    delegate(DbDataReader r) { return r.GetInt32(0) + ":" + r.GetString(1); });

                Assert.Equal("1:changed,99:new", string.Join(",", actual.ToArray()));

                List<decimal> qtys = db.Ado.SqlQuery<decimal>(
                    "SELECT " + Col(engine, "qty") + " FROM " + Ref(engine) + " ORDER BY " + Col(engine, "id"),
                    null,
                    delegate(DbDataReader r) { return r.GetDecimal(0); });

                Assert.Equal(new[] { 10m, 5m }, qtys.ToArray());
            });
        }

        /// <summary>
        /// <b><c>ExecuteXmlReader</c></b>：只有 SQL Server 有，其余四家必须<b>在执行前</b>明确拒绝。
        /// <para>
        /// 为什么带方言分支而不是跳过：声称支持一个方言做不到的能力，比"不支持"危险得多 ——
        /// 用户会在生产上撞见一条跑不通的语句。这里把"谁能、谁不能"钉成用例。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteXmlReader_只有SQLServer支持(DbEngine engine)
        {
            WithTable(engine, delegate(WaahDBLContext db)
            {
                if (engine != DbEngine.SqlServer)
                {
                    NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                    {
                        db.Ado.ExecuteXmlReader("SELECT " + Col(engine, "id") + " FROM " + Ref(engine) + " FOR XML AUTO");
                    });

                    // 消息里必须点明方言与替代路径（否则用户只知道"不行"，不知道"怎么办"）。
                    Assert.Contains(engine.ToString(), error.Message);
                    Assert.Contains("SQL Server", error.Message);
                    return;
                }

                using (XmlReader reader = db.Ado.ExecuteXmlReader(
                    "SELECT [id], [name] FROM [waahdbltest].[smoke_ado] ORDER BY [id] FOR XML AUTO"))
                {
                    // ★ 必须先 MoveToContent：ExecuteXmlReader 返回的读器初始停在 None，
                    //   直接 ReadOuterXml() 只会得到空串（第一版就是这样，断言"没找到 smoke_ado"）。
                    //   FOR XML AUTO 的多行是**并列元素、没有单一根**，所以逐个 ReadOuterXml 拼接。
                    StringBuilder xml = new StringBuilder();
                    reader.MoveToContent();
                    while (reader.NodeType == XmlNodeType.Element)
                    {
                        xml.Append(reader.ReadOuterXml());
                    }

                    string content = xml.ToString();

                    // 验「真的读到了 XML 内容」而不只是"没抛"：元素名来自表名，值来自行。
                    Assert.Contains("smoke_ado", content);
                    Assert.Contains("one", content);
                    Assert.Contains("two", content);
                }
            });
        }

        // ───────────────────────────── DDL ─────────────────────────────

        /// <summary>
        /// 列引用。<b>Oracle 必须带引号</b>：DDL 里列是用 <c>"id"</c>（小写带引号）建的，
        /// 而 SQL 里裸写 <c>id</c> 会被折成大写 <c>ID</c> ⇒ <c>ORA-00904: 标识符无效</c>（实测踩过）。
        /// </summary>
        private static string Col(DbEngine engine, string name)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[" + name + "]";

                case DbEngine.MySql:
                    return "`" + name + "`";

                default:
                    return "\"" + name + "\"";
            }
        }

        private static string Ref(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "[waahdbltest].[smoke_ado]";

                case DbEngine.MySql:
                    return "`waahdbltest`.`smoke_ado`";

                case DbEngine.Oracle:
                case DbEngine.Sqlite:
                    return "\"waahdbltest_smoke_ado\"";

                default:
                    return "\"waahdbltest\".\"smoke_ado\"";
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[smoke_ado] ([id] int NOT NULL PRIMARY KEY,"
                        + " [name] nvarchar(20) NOT NULL, [qty] decimal(18,6) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`smoke_ado` (`id` int NOT NULL PRIMARY KEY,"
                        + " `name` varchar(20) NOT NULL, `qty` decimal(18,6) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_smoke_ado\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"name\" VARCHAR2(20) NOT NULL, \"qty\" NUMBER(18,6) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_smoke_ado\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"name\" TEXT NOT NULL, \"qty\" NUMERIC NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"smoke_ado\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"name\" varchar(20) NOT NULL, \"qty\" numeric(18,6) NOT NULL)";
            }
        }

        private static string DropDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP TABLE IF EXISTS [waahdbltest].[smoke_ado]";

                case DbEngine.MySql:
                    return "DROP TABLE IF EXISTS `waahdbltest`.`smoke_ado`";

                case DbEngine.Oracle:
                    // ORA-00942 = 表不存在；其余错误照抛（不把「没权限」当「不存在」吞掉）。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_ado\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS \"waahdbltest_smoke_ado\"";

                default:
                    return "DROP TABLE IF EXISTS \"waahdbltest\".\"smoke_ado\"";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(DropDdl(engine));
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定（真建不出来会在下一步报出来）。
            }
        }
    }
}
