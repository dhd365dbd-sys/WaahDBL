using System;
using System.Linq.Expressions;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Sqlite
{
    /// <summary>
    /// 构建期否决（防线）测试。
    /// <para>
    /// 铁律：silent fallback 只允许"真正的等价降级"，语义不一致的一律显式失败。
    /// 每个用例同时断言 <see cref="NotSupportedException.Feature"/>——
    /// 只断言"抛了异常"太弱，无法区分是哪条防线触发的。
    /// </para>
    /// </summary>
    public class SqliteGuardTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 裸布尔作条件：<b>V67 起从「构建期否决」改为「构建期翻译」</b>。
        /// <para>
        /// 原先是直接抛（怕五库对「布尔值能否作条件」处理不一致）。
        /// 现在改成译成 <c>col = @p0</c> —— 五方言逐字相同的形态，
        /// 既绕开了 SQL Server 的 4145 与 Oracle 的 <c>NUMBER(1)</c>，也不再白扔这项能力。
        /// 位置语义的完整矩阵见 <c>CrossDialect/07-BooleanValueTests.cs</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 裸布尔作条件_译成等值比较()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<GuardProbe>().Where(x => x.IsActive).ToRendered();

                Assert.Equal(
                    "SELECT \"Id\", \"IsActive\", \"Name\", \"OptionalSeq\" FROM \"GuardProbe\""
                    + " WHERE \"IsActive\" = @p0",
                    rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal(true, rendered.Parameters[0].Value);
            }
        }

        [Fact]
        public void 布尔显式比较_正常放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 对照组：写成 == true 就是明确语义，应放行。
                string sql = db.From<GuardProbe>().Where(x => x.IsActive == true).ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"IsActive\", \"Name\", \"OptionalSeq\" FROM \"GuardProbe\""
                    + " WHERE \"IsActive\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void 与null做大小比较_构建期抛()
        {
            // ⚠️ 必须手工搭表达式树：C# 编译器会把 "x.OptionalSeq > null" 直接求值成常量 false
            //    （编译器警告 CS0464），表达式树里根本不会留下比较运算，防线也就无从触发。
            //    这条防线真正要防的是「动态构造表达式树」的场景。
            ParameterExpression parameter = Expression.Parameter(typeof(GuardProbe), "x");
            MemberExpression member = Expression.Property(parameter, "OptionalSeq");
            BinaryExpression body = Expression.GreaterThan(member, Expression.Constant(null, typeof(int?)));
            Expression<Func<GuardProbe, bool>> predicate =
                Expression.Lambda<Func<GuardProbe, bool>>(body, parameter);

            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException exception = Assert.Throws<NotSupportedException>(
                    () => db.From<GuardProbe>().Where(predicate).ToRendered().Sql);

                Assert.Equal("null 比较", exception.Feature);
            }
        }

        [Fact]
        public void 不支持的方法调用_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // string.IsNullOrEmpty 属"不支持清单"（主计划 §4.16.5），
                // 必须显式失败并给出替代写法，而不是静默生成错误的 SQL。
                NotSupportedException exception = Assert.Throws<NotSupportedException>(
                    () => db.From<GuardProbe>().Where(x => string.IsNullOrEmpty(x.Name)).ToRendered().Sql);

                Assert.Equal("方法调用", exception.Feature);
            }
        }

        [Fact]
        public void 未配置连接时执行_抛出可读错误()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 渲染不需要连接，执行需要——两者的分界必须在错误信息里说清。
                InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                    () => db.From<GuardProbe>().ToList());

                Assert.Contains("连接工厂", exception.Message);
            }
        }

        [Fact]
        public void 未指定方言_构造时抛()
        {
            WaahDBLOptions options = new WaahDBLOptions();

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                () => new WaahDBLContext(options));

            Assert.Contains("未指定方言", exception.Message);
        }
    }
}
