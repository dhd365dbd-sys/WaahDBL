using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 服务端最低版本的<b>声明</b>（D164）。
    /// <para>
    /// 这里只断「谁声明了、声明的值是多少」；门禁本身的比较逻辑在
    /// <c>WaahDBL.Core.Tests.ServerVersionGuardTests</c>，端到端行为由真库用例覆盖
    /// （实测实例 16.0，门禁放行）。
    /// </para>
    /// </summary>
    public class ServerVersionRequirementTests
    {
        /// <summary>
        /// SQL Server 必须声明 <b>11.0（2012）</b> —— 分页统一渲染成 <c>OFFSET … FETCH</c>，
        /// 本库不生成 <c>ROW_NUMBER()</c> 回退。
        /// </summary>
        [Fact]
        public void SqlServer_声明最低2012()
        {
            SqlServerDialect dialect = new SqlServerDialect();
            IMinimumServerVersionDialect declared = Assert.IsAssignableFrom<IMinimumServerVersionDialect>(dialect);

            Assert.Equal(new Version(11, 0), declared.MinimumServerVersion);
            Assert.Contains("OFFSET", declared.ServerVersionRequirement);
        }

        /// <summary>
        /// 其余四家<b>都不声明</b> —— 它们的分页语法（<c>LIMIT</c> / <c>FETCH FIRST</c>）在
        /// 各自受支持的基线里就存在，没有「同一条 API 在不同版本上形态不同」的问题。
        /// <para>
        /// 这条是反向断言：万一将来有人顺手给某家也加上声明，却忘了评估老版本兼容性，
        /// 这里会红。
        /// </para>
        /// </summary>
        [Fact]
        public void 其余四家_不声明版本门槛()
        {
            // 用反射而不是 `is`：后者因为「编译器看得见类型没有实现该接口」会报 CS0184（恒假），
            // 而这条断言的本意正是「恒假」—— 换成 IsAssignableFrom 既表达同一件事，又不会制造警告，
            // 还顺带覆盖了「将来通过基类间接实现」的情况。
            Assert.False(typeof(IMinimumServerVersionDialect).IsAssignableFrom(typeof(PostgreSqlDialect)));
            Assert.False(typeof(IMinimumServerVersionDialect).IsAssignableFrom(typeof(MySqlDialect)));
            Assert.False(typeof(IMinimumServerVersionDialect).IsAssignableFrom(typeof(OracleDialect)));
            Assert.False(typeof(IMinimumServerVersionDialect).IsAssignableFrom(typeof(SqliteDialect)));
        }
    }
}
