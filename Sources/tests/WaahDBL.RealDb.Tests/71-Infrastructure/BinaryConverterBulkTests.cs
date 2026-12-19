using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// <b>文本 → 二进制</b>（改类型的转换器，D358）：库里存 <c>0xFF</c> + UTF-8(原文)。
    /// <para>
    /// ★ <b>为什么不是「直接 UTF-8 编码」</b>：那样写进去的字节是<b>合法 UTF-8</b>，
    /// 驱动把它当文本处理也会得到<b>完全相同的字节</b> —— 用例无法区分「走了二进制」
    /// 与「碰巧等价」。实测证据：把 PG 的 <c>ResolveNpgsqlDbType(ProviderType)</c> 改回
    /// <c>ClrType</c>（文本），15 条<b>全绿</b>。
    /// </para>
    /// <para>
    /// <c>0xFF</c> 在 UTF-8 里是<b>非法起始字节</b>：真按文本写，要么编码抛错、要么字节被改写。
    /// 于是「二进制通道」与「文本通道」从此可区分。
    /// </para>
    /// </summary>
    public sealed class EncodedPayloadConverter : ValueConverter<string, byte[]>
    {
        /// <summary>库端字节的前缀（非法 UTF-8 起始字节，模型侧不可见）。</summary>
        internal static readonly byte[] Prefix = new byte[] { 0xFF };

        /// <summary>构造双向映射。</summary>
        public EncodedPayloadConverter()
            : base(
                v => Concat(Prefix, Encoding.UTF8.GetBytes(v)),
                v =>
                {
                    if (v.Length == 0 || v[0] != Prefix[0])
                    {
                        throw new InvalidOperationException(
                            "库里的二进制值缺少前缀 0xFF（长度 " + v.Length + "）："
                            + BitConverter.ToString(v) + " —— 说明写入时没走转换器。");
                    }

                    return Encoding.UTF8.GetString(v, 1, v.Length - 1);
                })
        {
        }

        /// <summary>把两个字节数组拼起来（避免为一行测试引入 LINQ）。</summary>
        internal static byte[] Concat(byte[] head, byte[] tail)
        {
            byte[] result = new byte[head.Length + tail.Length];
            Buffer.BlockCopy(head, 0, result, 0, head.Length);
            Buffer.BlockCopy(tail, 0, result, head.Length, tail.Length);
            return result;
        }
    }

    /// <summary>两种实体映射共用的属性面（一份断言逻辑跑两套映射）。</summary>
    public interface IRetBinProbe
    {
        /// <summary>自增主键。</summary>
        int Id { get; set; }

        /// <summary>业务名（把读回的行对回原样本）。</summary>
        string Name { get; set; }

        /// <summary>二进制载荷（模型侧 string，库里二进制）。</summary>
        string Payload { get; set; }
    }

    /// <summary>
    /// <b>二进制载体（<c>string → byte[]</c> 转换器）在三条批量通道上的端到端验证</b>（D358）。
    /// <para>
    /// 断言是<b>逐字节</b>的，不是「能跑通」：
    /// </para>
    /// <list type="number">
    /// <item>用 ORM 读回 —— 证明转换器双向正确；</item>
    /// <item><b>再用裸 SQL 读原始字节，与 <c>Encoding.UTF8.GetBytes(原文)</c> 逐字节比</b> ——
    /// 只做第 1 条不够：读写两侧的转换器如果同错（比如都把二进制当文本），往返也能过。
    /// 第 2 条才能证明库里存的是<b>真正的二进制</b>且内容一字不差。</item>
    /// </list>
    /// <para>
    /// ★ <b>三条通道是三个独立实现</b>，必须分开测（这正是 D358 发现问题的原因）：
    /// ① 原生批量（<c>IBulkInsertDialect</c>）；② 回写 Id（<c>IBulkInsertIdentityDialect</c>，
    /// SQL Server 另有一套 staging <c>DataTable</c>、Oracle 另一套数组绑定）；
    /// ③ 批量 UPDATE/DELETE 的 staging 灌数（<c>IUpdateDeleteBulkDialect.BulkLoad</c>，
    /// MySQL 在这条路上<b>完全不应用转换器</b>）。
    /// </para>
    /// <para>
    /// ★ <b>样本刻意包含三类容易错的</b>：多字节（中文，按 char 数算长度会截断）、
    /// 内嵌 <c>\0</c>（字符串拼接/截断会吃掉）、3000 字节（超过 Oracle <c>RAW(2000)</c> 上限，
    /// 只能走 <c>BLOB</c>）。不含空串 —— Oracle 把 <c>''</c> 当 NULL，那是另一条已知语义（D185）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BinaryConverterBulkTests
    {
        private const string Schema = "waahdbltest";

        private const string Table = "ret_bin";

        /// <summary>五条样本（见类注释：为什么是这五条）。</summary>
        private static readonly string[] Payloads = new string[]
        {
            "abc",
            "中文-A",
            "A\u0000B",
            new string('x', 3000),
            "line1\nline2\ttab"
        };

        // ─────────────── 实体（两个：SQLite 不带 schema） ───────────────

        /// <summary>带 schema 的映射（SS / PG / MySQL / Oracle 共用）。</summary>
        [Table("ret_bin", Schema = "waahdbltest")]
        public class RetBinProbe : IRetBinProbe
        {
            /// <inheritdoc />
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            /// <inheritdoc />
            [Column(Name = "name")]
            public string Name { get; set; }

            /// <inheritdoc />
            [Column(Name = "payload")]
            [ValueConverter(typeof(EncodedPayloadConverter))]
            public string Payload { get; set; }
        }

        /// <summary>SQLite 的映射（无 schema）。</summary>
        [Table("ret_bin")]
        public class RetBinProbeLocal : IRetBinProbe
        {
            /// <inheritdoc />
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            /// <inheritdoc />
            [Column(Name = "name")]
            public string Name { get; set; }

            /// <inheritdoc />
            [Column(Name = "payload")]
            [ValueConverter(typeof(EncodedPayloadConverter))]
            public string Payload { get; set; }
        }

        // ─────────────── 三条用例 ───────────────

        /// <summary><b>① 原生批量通道</b>（SQLite 无原生通道，走多行 VALUES）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 原生批量_二进制转换器_逐字节一致(DbEngine engine)
        {
            Run(engine, Channel.Native);
        }

        /// <summary><b>② 回写 Id 通道</b>（D351）：与原生通道是两套取值代码。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 回写Id_二进制转换器_逐字节一致(DbEngine engine)
        {
            Run(engine, Channel.Identity);
        }

        /// <summary><b>③ 批量 UPDATE 的 staging 灌数</b>：第三条独立实现（SQLite 无此通道）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 批量UPDATE的staging_二进制转换器_逐字节一致(DbEngine engine)
        {
            Run(engine, Channel.BulkUpdate);
        }

        /// <summary>三条批量通道。</summary>
        private enum Channel
        {
            Native,
            Identity,
            BulkUpdate
        }

        // ─────────────── 实现 ───────────────

        private static void Run(DbEngine engine, Channel channel)
        {
            if (engine == DbEngine.Sqlite)
            {
                RunCore<RetBinProbeLocal>(engine, channel, null);
                return;
            }

            RunCore<RetBinProbe>(engine, channel, Schema);
        }

        private static void RunCore<T>(DbEngine engine, Channel channel, string schema)
            where T : class, IRetBinProbe, new()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // 批量 UPDATE 的 staging 通道只有实现了 IUpdateDeleteBulkDialect 的方言有。
                if (channel == Channel.BulkUpdate && !(db.Dialect is IUpdateDeleteBulkDialect))
                {
                    return;
                }

                CreateTable(engine, db);

                try
                {
                    List<T> rows = new List<T>(Payloads.Length);
                    for (int i = 0; i < Payloads.Length; i++)
                    {
                        T row = new T();
                        row.Name = "row-" + i.ToString(CultureInfo.InvariantCulture);
                        row.Payload = Payloads[i];
                        rows.Add(row);
                    }

                    if (channel == Channel.Identity
                        || (channel == Channel.BulkUpdate && engine != DbEngine.Sqlite))
                    {
                        // BulkUpdate 需要主键定位：插入时就回写 Id（否则 rows[i].Id == 0，UPDATE 匹配不到任何行）。
                        BulkResult result = db.InsertInto<T>()
                            .Values(rows)
                            .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                        Assert.Equal(Payloads.Length, result.AffectedRows);
                        Assert.Equal(Payloads.Length, result.Identities.Count);
                    }
                    else
                    {
                        BulkConfig config = new BulkConfig
                        {
                            // ★ SQLite 没有原生通道（SupportsNativeBulk = false）⇒ 只能多行 VALUES；
                            //   MySQL 的 MySqlBulkCopy 会把「转换器产出的二进制」写成十六进制文本
                            //   （见 MySqlDialect.BulkInsert 的 D358 说明）⇒ 用 Auto 在握手期降级。
                            Strategy = engine == DbEngine.Sqlite || engine == DbEngine.MySql
                                ? BulkStrategy.Auto
                                : BulkStrategy.ForceBulkCopy
                        };

                        BulkResult result = db.InsertInto<T>().Values(rows).ExecuteBulk(config);

                        if (engine == DbEngine.MySql)
                        {
                            // 断言「确实降级了」—— 否则这条用例可能在一条已知有损的通道上跑。
                            Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                        }
                    }

                    if (channel == Channel.BulkUpdate)
                    {
                        // 换一批载荷，走 staging 灌数 → JOIN/MERGE 回写目标表。
                        for (int i = 0; i < rows.Count; i++)
                        {
                            rows[i].Payload = "upd-" + Payloads[i];
                        }

                        db.Update<T>()
                            .Set(x => x.Payload)
                            .BulkThreshold(2)   // 5 行 ≥ 阈值 ⇒ 走 L3（临时表）通道
                            .Values(rows)
                            .Execute();
                    }

                    AssertRoundTrip(db, engine, schema, channel == Channel.BulkUpdate);
                }
                finally
                {
                    DropTable(engine, db);
                }
            }
        }

        /// <summary>读回并逐字节校验。</summary>
        private static void AssertRoundTrip(
            WaahDBLContext db, DbEngine engine, string schema, bool updated)
        {
            if (engine == DbEngine.Sqlite)
            {
                List<RetBinProbeLocal> read = db.From<RetBinProbeLocal>().ToList();
                AssertRows(db, engine, schema, read, updated);
                return;
            }

            List<RetBinProbe> rows = db.From<RetBinProbe>().ToList();
            AssertRows(db, engine, schema, rows, updated);
        }

        private static void AssertRows<T>(
            WaahDBLContext db, DbEngine engine, string schema, List<T> rows, bool updated)
            where T : IRetBinProbe
        {
            Assert.Equal(Payloads.Length, rows.Count);

            string qualified = QualifiedTableName.Render(db.Dialect, schema, Table);
            string sql = "SELECT " + db.Dialect.QuoteIdentifier("payload")
                + " FROM " + qualified
                + " WHERE " + db.Dialect.QuoteIdentifier("id") + " = ";

            for (int i = 0; i < rows.Count; i++)
            {
                int index = IndexOfName(rows[i].Name);
                Assert.True(index >= 0, "读回了意料之外的行：" + rows[i].Name);

                string expected = updated ? "upd-" + Payloads[index] : Payloads[index];

                // ① 转换器往返（ORM 通道）。
                Assert.Equal(expected, rows[i].Payload);

                // ② 库里的原始字节必须与 UTF-8 编码逐字节相同。
                byte[] actual = AsBytes(db.Ado.ExecuteScalar(
                    sql + rows[i].Id.ToString(CultureInfo.InvariantCulture)));
                byte[] wanted = EncodedPayloadConverter.Concat(
                    EncodedPayloadConverter.Prefix, Encoding.UTF8.GetBytes(expected));

                Assert.True(actual != null, "第 " + index.ToString(CultureInfo.InvariantCulture) + " 行读回的二进制是 null。");
                Assert.Equal(wanted.Length, actual.Length);

                for (int b = 0; b < wanted.Length; b++)
                {
                    // 逐字节比：哪一位不对、差多少，报文直接看得出来。
                    Assert.Equal(wanted[b], actual[b]);
                }
            }
        }

        private static int IndexOfName(string name)
        {
            for (int i = 0; i < Payloads.Length; i++)
            {
                if ("row-" + i.ToString(CultureInfo.InvariantCulture) == name)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// 把读回值当字节数组。ODP.NET 对 <c>BLOB</c> 的标量读回是 <c>OracleBlob</c>（LOB 定位器），
        /// 取 <c>.Value</c> —— 用反射是为了不让测试工程编译期依赖 Oracle 驱动类型。
        /// </summary>
        private static byte[] AsBytes(object value)
        {
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            byte[] bytes = value as byte[];
            if (bytes != null)
            {
                return bytes;
            }

            PropertyInfo property = value.GetType().GetProperty("Value");
            if (property != null)
            {
                bytes = property.GetValue(value, null) as byte[];
                if (bytes != null)
                {
                    return bytes;
                }
            }

            throw new InvalidOperationException(
                "无法把读回值 " + value.GetType().FullName + " 当成字节数组。");
        }

        // ─────────────── 建表 / 删表 ───────────────

        private static void CreateTable(DbEngine engine, WaahDBLContext db)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    db.Ado.ExecuteSql(
                        "IF OBJECT_ID('waahdbltest.ret_bin','U') IS NOT NULL DROP TABLE [waahdbltest].[ret_bin]");
                    db.Ado.ExecuteSql(
                        "CREATE TABLE [waahdbltest].[ret_bin] ("
                        + "[id] int IDENTITY(1,1) PRIMARY KEY, "
                        + "[name] varchar(50) NULL, "
                        + "[payload] varbinary(max) NULL)");
                    break;

                case DbEngine.PostgreSql:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"ret_bin\"");
                    db.Ado.ExecuteSql(
                        "CREATE TABLE \"waahdbltest\".\"ret_bin\" ("
                        + "\"id\" serial PRIMARY KEY, "
                        + "\"name\" varchar(50), "
                        + "\"payload\" bytea)");
                    break;

                case DbEngine.MySql:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`ret_bin`");
                    db.Ado.ExecuteSql(
                        "CREATE TABLE `waahdbltest`.`ret_bin` ("
                        + "`id` int NOT NULL AUTO_INCREMENT, "
                        + "`name` varchar(50) NULL, "
                        + "`payload` longblob NULL, "
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                    break;

                case DbEngine.Oracle:
                    DropTable(DbEngine.Oracle, db);
                    db.Ado.ExecuteSql(
                        "BEGIN EXECUTE IMMEDIATE 'CREATE TABLE \"waahdbltest_ret_bin\" ("
                        + "\"id\" NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "
                        + "\"name\" VARCHAR2(50), "
                        + "\"payload\" BLOB)'; END;");
                    break;

                case DbEngine.Sqlite:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS ret_bin");
                    db.Ado.ExecuteSql(
                        "CREATE TABLE ret_bin ("
                        + "id INTEGER PRIMARY KEY AUTOINCREMENT, "
                        + "name TEXT, "
                        + "payload BLOB)");
                    break;
            }
        }

        private static void DropTable(DbEngine engine, WaahDBLContext db)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    db.Ado.ExecuteSql(
                        "IF OBJECT_ID('waahdbltest.ret_bin','U') IS NOT NULL DROP TABLE [waahdbltest].[ret_bin]");
                    break;

                case DbEngine.PostgreSql:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"ret_bin\"");
                    break;

                case DbEngine.MySql:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`ret_bin`");
                    break;

                case DbEngine.Oracle:
                    db.Ado.ExecuteSql(
                        "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_ret_bin\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                    break;

                case DbEngine.Sqlite:
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS ret_bin");
                    break;
            }
        }
    }
}
