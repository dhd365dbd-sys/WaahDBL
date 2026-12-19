using System;
using System.Data;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>枚举按底层类型绑定 / 读回</b>（P37）—— 纯逻辑，不连库。
    /// <para>
    /// <b>缺陷形态</b>：<c>TypeRegistry</c> 对枚举一律返回 <c>DbType.Int32</c>
    /// （原注释自己标着「已知疑点：底层为 long 的 enum 也会被声明成 Int32，写入时可能溢出」）。
    /// 真库实测（2026-11-15）：<c>enum : long</c> 的值 50 亿在
    /// SQL Server 上 <c>OverflowException</c>、PostgreSQL 直接拒绝（枚举值配 Bigint），
    /// Oracle 更早一步——读回时 <c>NUMBER</c> 给的是 <c>decimal</c>，
    /// <c>Enum.ToObject</c> 不接受（"must be an enum base or an underlying type … such as an Int32"）。
    /// </para>
    /// <para>
    /// 修法三处：① <see cref="TypeRegistry"/> 按 <c>Enum.GetUnderlyingType</c> 递归；
    /// ② <c>ParameterBinder</c> 把值摊成底层类型（驱动不接受「枚举类型 + 数值 DbType」）；
    /// ③ <c>EntityReader</c> 读回前先归一到底层类型。
    /// 真库用例见 <c>16-ParameterBinding/02-EnumUnderlyingTypeTests</c>。
    /// </para>
    /// </summary>
    public class EnumUnderlyingTypeTests
    {
        public enum IntEnum
        {
            A = 1,
        }

        public enum LongEnum : long
        {
            Small = 1,
            Huge = 5000000000L,
        }

        public enum ByteEnum : byte
        {
            A = 1,
        }

        public enum UIntEnum : uint
        {
            Big = 4000000000,
        }

        private static DbType ResolveDbType(Type type)
        {
            DbType dbType;
            Assert.True(TypeRegistry.TryResolve(type, out dbType), "TryResolve 应支持 " + type.Name);
            return dbType;
        }

        /// <summary>底层 <c>int</c> → Int32（与修复前一致，不能回归）。</summary>
        [Fact]
        public void 底层int的枚举_映射Int32()
        {
            Assert.Equal(DbType.Int32, ResolveDbType(typeof(IntEnum)));
            Assert.Equal(DbType.Int32, ResolveDbType(typeof(IntEnum?)));
        }

        /// <summary><b>底层 <c>long</c> → Int64</b>（这是缺陷的正题）。</summary>
        [Fact]
        public void 底层long的枚举_映射Int64()
        {
            Assert.Equal(DbType.Int64, ResolveDbType(typeof(LongEnum)));
        }

        /// <summary>
        /// 底层 <c>byte</c> → Int32（<b>不是</b> Byte）：<c>byte</c> 本身不在列类型白名单里
        /// （见 <see cref="TypeRegistry"/> 的 Map，只有 int/short/long/uint…），
        /// 枚举因此落到兜底的 Int32。值仍是 byte 装箱、驱动力会按 Int32 收 —— 不丢信息。
        /// <para>
        /// 这条写出来是为了**钉住"兜底不是错"**：将来若给 byte 开了列支持，
        /// 这里会红，提醒同步更新枚举的映射。
        /// </para>
        /// </summary>
        [Fact]
        public void 底层byte的枚举_映射Int32()
        {
            Assert.Equal(DbType.Int32, ResolveDbType(typeof(ByteEnum)));
        }

        /// <summary>
        /// 底层 <c>uint</c> → Int64：与 D184 的「无符号整数统一用 long 载体」同一条规则
        /// （`DbType.UInt32` 在 SS / PG / Oracle 上不被支持）。
        /// </summary>
        [Fact]
        public void 底层uint的枚举_映射Int64()
        {
            Assert.Equal(DbType.Int64, ResolveDbType(typeof(UIntEnum)));
        }

        /// <summary>
        /// <b>读回：驱动给的 decimal 也要能装进 <c>enum : long</c></b>（Oracle 的 NUMBER 就是 decimal）。
        /// <para>
        /// 修复前这条直接抛 <c>ArgumentException: The value passed in must be an enum base …</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 读回_decimal大值_能装进long枚举()
        {
            object result = WaahDBL.Materialize.EntityReader.CoerceScalar(5000000000m, typeof(LongEnum));

            Assert.Equal(LongEnum.Huge, result);
        }

        /// <summary>读回：驱动给 long（SQLite 的 INTEGER）同样要能装进去。</summary>
        [Fact]
        public void 读回_long值_能装进long枚举()
        {
            Assert.Equal(LongEnum.Huge, WaahDBL.Materialize.EntityReader.CoerceScalar(5000000000L, typeof(LongEnum)));
        }

        /// <summary>
        /// <b>异步读器重载已与同步版对齐</b>（P37）：同步 6 个形态，异步必须也是 6 个 ——
        /// 此前只有 2 个（缺 <c>CommandBehavior</c> 与 <c>commandTimeout</c> 各两个），
        /// 异步调用方想指定行为/超时只能绕到 <c>WaahDBLContext</c>。
        /// <para>
        /// 这里用反射数一遍：只要有人删掉一个重载就会红。
        /// </para>
        /// </summary>
        [Fact]
        public void 异步读器重载_与同步版数量一致()
        {
            MethodInfo[] sync = typeof(Ado).GetMethods(BindingFlags.Public | BindingFlags.Instance);
            int syncCount = 0;
            int asyncCount = 0;

            for (int i = 0; i < sync.Length; i++)
            {
                if (sync[i].Name == "ExecuteReader")
                {
                    syncCount++;
                }
                else if (sync[i].Name == "ExecuteReaderAsync")
                {
                    asyncCount++;
                }
            }

            Assert.Equal(6, syncCount);
            Assert.Equal(6, asyncCount);
        }

        /// <summary>
        /// 新增的两个 <c>CommandBehavior</c> 重载要真的把 behavior 传下去：
        /// <c>CloseConnection</c> 必须仍然被构建期拒绝（这正是「传下去了」的证据）。
        /// </summary>
        [Fact]
        public async Task 异步读器_behavior重载_仍拒绝CloseConnection()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    async delegate
                    {
                        await db.Ado.ExecuteReaderAsync(
                            CommandBehavior.CloseConnection, "SELECT id FROM t");
                    });
            }
        }

        /// <summary>超时重载要真的把超时设到命令上。</summary>
        [Fact]
        public async Task 异步读器_超时重载_把超时传到命令()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (System.Data.Common.DbDataReader reader =
                    await db.Ado.ExecuteReaderAsync("SELECT id FROM t", 7))
                {
                    Assert.True(reader.Read());
                }
            }

            // FakeConnection 记下最后一条命令的超时（见 FakeCommand.CommandTimeout 的重写）。
            Assert.Equal(7, connection.LastCommandTimeout);
        }

        private static DataTable BuildTable()
        {
            DataTable table = new DataTable();
            table.Columns.Add("id", typeof(int));
            table.Rows.Add(1);
            return table;
        }

        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }
    }
}
