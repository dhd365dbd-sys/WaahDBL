using System;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ParameterBinding
{
    /// <summary>
    /// <b><c>enum : long</c> 必须按底层类型绑定</b>（P37）。
    /// <para>
    /// <b>缺陷形态</b>：<c>TypeRegistry</c> 对枚举一律返回 <c>DbType.Int32</c>
    /// （注释里自己标了「已知疑点：底层为 long 的 enum 也会被声明成 Int32，写入时可能溢出」）。
    /// 枚举值超过 21 亿时，声明成 Int32 的那条参数要么被驱动拒绝、要么被静默截断。
    /// </para>
    /// <para>
    /// 这条用例的价值：枚举没有转换器时它就是「整数列」，用户不会想到还要处理溢出 ——
    /// 而 <c>enum : long</c> 的<b>唯一理由</b>就是装得下超过 int 的取值。
    /// </para>
    /// </summary>
    public class EnumUnderlyingTypeTests
    {
        private const string TableName = "smoke_enum_long";

        /// <summary>底层是 <c>long</c>：Huge 超过 <c>int.MaxValue</c>（2147483647）。</summary>
        public enum BigEnum : long
        {
            Small = 1,
            Huge = 5000000000L,
        }

        [Table(TableName, Schema = RealDbTargets.TestSchema)]
        public class EnumProbeRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "kind")]
            public BigEnum Kind { get; set; }
        }

        private static string Rel(DbEngine engine)
        {
            return RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName);
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE " + Rel(engine) + " ([id] int NOT NULL PRIMARY KEY, [kind] bigint NOT NULL)";
                case DbEngine.PostgreSql:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" int NOT NULL PRIMARY KEY, \"kind\" bigint NOT NULL)";
                case DbEngine.MySql:
                    return "CREATE TABLE " + Rel(engine) + " (`id` int NOT NULL PRIMARY KEY, `kind` bigint NOT NULL)";
                case DbEngine.Oracle:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"kind\" NUMBER(19) NOT NULL)";
                default:
                    return "CREATE TABLE " + Rel(engine) + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"kind\" INTEGER NOT NULL)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                if (engine == DbEngine.Oracle)
                {
                    db.Ado.ExecuteSql(
                        "BEGIN EXECUTE IMMEDIATE 'DROP TABLE " + Rel(engine) + "'; "
                        + "EXCEPTION WHEN OTHERS THEN NULL; END;");
                }
                else
                {
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + Rel(engine));
                }
            }
            catch
            {
                // 建表失败时表可能不存在 —— 清理不该顶掉原始异常。
            }
        }

        /// <summary>
        /// <b><c>enum : long</c> 的大值必须原样往返</b>：写 50 亿、读回 50 亿。
        /// <para>
        /// 修复前 <c>DbType.Int32</c>：SQL Server / PG 等驱动拒绝或截断，值不可能是 50 亿。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 长整型枚举的大值_往返不变(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<EnumProbeRow>()
                        .Values(new EnumProbeRow { Id = 1, Kind = BigEnum.Huge })
                        .Execute();

                    EnumProbeRow row = db.From<EnumProbeRow>("e")
                        .Where(e => e.Id == 1)
                        .First();

                    Assert.Equal(BigEnum.Huge, row.Kind);

                    // 库里的字面值也必须是 50 亿（防止「绑成 Int32 后被驱动截断成别的数」）。
                    Assert.Equal(5000000000L, Convert.ToInt64(
                        db.Ado.ExecuteScalar("SELECT " + (engine == DbEngine.Oracle
                            ? "\"kind\"" : "kind") + " FROM " + Rel(engine))));
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// 小值不受影响（对照组）：<c>enum : long</c> 的小值在修复前后都往返正常 ——
        /// 缺陷只在超过 21 亿时显形，这也是它一直没被发现的原因。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 长整型枚举的小值_往返不变(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<EnumProbeRow>()
                        .Values(new EnumProbeRow { Id = 2, Kind = BigEnum.Small })
                        .Execute();

                    Assert.Equal(BigEnum.Small,
                        db.From<EnumProbeRow>("e").Where(e => e.Id == 2).First().Kind);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }
    }
}
