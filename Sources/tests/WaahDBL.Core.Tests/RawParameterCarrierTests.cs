using System;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using WaahDBL.Dialect;
using WaahDBL.Expressions;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// P82：参数载体（<c>Sql.Param</c>）、单泛型入口的 <b>CLR 形状</b>、以及跳区扫描器。
    /// <para>
    /// 与 <see cref="RawFragmentGuardTests"/> 分工：那边验「什么时候不许渲染」，这边验
    /// 「载体是什么 / 约束挂没挂上 / 扫描器看得见什么」。
    /// </para>
    /// </summary>
    public class RawParameterCarrierTests
    {
        private static WaahDBLContext Create()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ═══════════ 载体工厂 ═══════════

        /// <summary>两参重载：只带名字与值，类型声明留给白名单推导。</summary>
        [Fact]
        public void Param工厂_两参重载_字段正确()
        {
            ParamNode node = Sql.Param("qty", 5m);

            Assert.Equal("qty", node.Name);
            Assert.Equal(5m, node.Value);
            Assert.Null(node.DbType);
            Assert.Null(node.Size);
            Assert.Null(node.Precision);
            Assert.Null(node.Scale);
        }

        /// <summary>六参重载：显式声明全字段。</summary>
        [Fact]
        public void Param工厂_六参重载_字段正确()
        {
            ParamNode node = Sql.Param("d", "X", DbType.AnsiString, 20, (byte)10, (byte)2);

            Assert.Equal("d", node.Name);
            Assert.Equal("X", node.Value);
            Assert.Equal(DbType.AnsiString, node.DbType);
            Assert.Equal(20, node.Size);
            Assert.Equal((byte)10, node.Precision);
            Assert.Equal((byte)2, node.Scale);
        }

        /// <summary>
        /// ★ 载体工厂是<b>真工厂</b>，不是表达式树标记 —— 在表达式树外直接调用必须正常返回，
        /// 不能抛「运行期被调用说明误用」。
        /// <para>
        /// 这条不是形式主义：翻译器靠 <c>Expression.Lambda(...).Compile().DynamicInvoke()</c> 求值实参，
        /// 对 <c>MethodCallExpression</c> 是<b>真调用</b>。工厂要是写成 <c>throw</c> 桩，
        /// 整条参数位在第一步就死了（P79 实测）。
        /// </para>
        /// </summary>
        [Fact]
        public void Param工厂_可在表达式树外直接调用()
        {
            ParamNode node = Sql.Param("n", 1);

            Assert.NotNull(node);
            Assert.Equal("n", node.Name);
        }

        // ═══════════ 类型声明：推导 vs 显式 ═══════════

        /// <summary>
        /// 不给显式声明时走白名单推导；<c>decimal</c> 另补 (18,6) 兜底
        /// （不给 Scale 的部分 ADO.NET 版本会按 0 截断，0.125 静默存成 0.13）。
        /// </summary>
        [Fact]
        public void 白名单推导_decimal补精度与标度()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("qty > @n", Sql.Param("n", 5m)))
                    .Select(x => x)
                    .ToRendered();

                ParameterSpec spec = rendered.Parameters[0];
                Assert.Equal(DbType.Decimal, spec.DbType);
                Assert.Equal((byte)18, spec.Precision);
                Assert.Equal((byte)6, spec.Scale);
            }
        }

        /// <summary>
        /// 显式声明<b>覆盖</b>推导：<c>DateTimeOffset</c> 本来推不出 <c>DbType</c>，
        /// 显式给出后必须落到参数上。
        /// </summary>
        [Fact]
        public void 显式声明_覆盖白名单推导()
        {
            using (WaahDBLContext db = Create())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>(
                        "created_at > @d",
                        Sql.Param("d", new DateTimeOffset(2026, 10, 8, 0, 0, 0, TimeSpan.Zero),
                            DbType.DateTimeOffset, null, null, null)))
                    .Select(x => x)
                    .ToRendered();

                ParameterSpec spec = rendered.Parameters[0];
                Assert.Equal("@d", spec.Name);
                Assert.Equal(DbType.DateTimeOffset, spec.DbType);
            }
        }

        // ═══════════ 单泛型入口的 CLR 形状（反射钉住）═══════════

        /// <summary>
        /// <c>Sql.Raw&lt;T&gt;</c> <b>不能</b>有泛型约束 —— 值类型白名单是在<b>构建期</b>判的
        /// （见 <see cref="RawFragmentGuardTests"/> 守卫⑥），不是靠 CLR 约束。
        /// <para>
        /// ★ 这条<b>必须靠反射</b>：约束是编译期概念。任何「顺手加个 <c>where T : struct</c> 更安全」
        /// 的改动都会把最常见的 <c>string</c> 值位一并挡掉，而行为测试覆盖不到这一点。
        /// </para>
        /// <para>
        /// 沿革：P80 曾用 <c>Number&lt;T&gt; where T : INumber&lt;T&gt;</c> 把非数字挡在编译期；
        /// P82 硬切换为单入口后该约束被移除，拦截点从<b>编译期</b>挪到<b>构建期</b>（守卫⑥）。
        /// </para>
        /// </summary>
        [Fact]
        public void Raw通道_没有任何泛型约束()
        {
            MethodInfo method = typeof(Sql).GetMethod("Raw");
            Assert.NotNull(method);
            Assert.True(method.IsGenericMethodDefinition);

            Type parameter = method.GetGenericArguments()[0];
            Assert.Empty(parameter.GetGenericParameterConstraints());
            Assert.Equal(GenericParameterAttributes.None, parameter.GenericParameterAttributes);
        }

        /// <summary>
        /// 实参统一为 <c>(string, ParamNode[])</c>，且末位必须是 <c>params</c>
        /// —— 裸值 / 混装 / 字典在<b>编译期</b>就报 <c>CS1503</c>。
        /// </summary>
        [Fact]
        public void Raw通道的实参类型是片段加载体数组()
        {
            MethodInfo method = typeof(Sql).GetMethod("Raw");
            Assert.NotNull(method);

            ParameterInfo[] parameters = method.GetParameters();
            Assert.Equal(2, parameters.Length);
            Assert.Equal(typeof(string), parameters[0].ParameterType);
            Assert.Equal(typeof(ParamNode[]), parameters[1].ParameterType);

            // params 展开语义不能丢：丢了就写不成 Raw<bool>("f", Sql.Param(…), Sql.Param(…))。
            Assert.True(parameters[1].GetCustomAttributes(typeof(ParamArrayAttribute), false).Length > 0);
        }

        /// <summary>
        /// ★ <b>方法名与嵌套类型名不可共存</b>（P82 实测 <c>CS0102</c>）：
        /// <c>Sql</c> 上既然有方法 <c>Raw&lt;T&gt;</c>，就不能再有嵌套类 <c>Raw</c>。
        /// <para>
        /// 这条断言防的是「有人想把三通道加回来」—— 直接加会得到一句 <c>CS0102</c>，
        /// 但若先把方法改名再加回来，就没人拦得住了；有了本用例，删掉嵌套类这件事是被钉住的。
        /// </para>
        /// </summary>
        [Fact]
        public void Sql上没有名为Raw的嵌套类型()
        {
            Assert.Null(typeof(Sql).GetNestedType("Raw", BindingFlags.Public));
            Assert.Null(typeof(Sql).GetNestedType("Raw", BindingFlags.NonPublic));
        }

        // ═══════════ 跳区扫描器 ═══════════

        /// <summary><c>@@变量</c> 是系统变量，不是参数占位 —— 必须整体跳过。</summary>
        [Fact]
        public void 扫描器_跳过系统变量()
        {
            List<RawPlaceholderHit> hits = RawPlaceholderScanner.Scan("@@version IS NOT NULL AND n > @n");

            Assert.Single(hits);
            Assert.Equal("n", hits[0].Name);
            Assert.False(hits[0].InsideLiteral);
        }

        /// <summary>字符串 / 标识符引号区与注释区内的命中必须<b>标记出来</b>（守卫⑤ 靠这个标记）。</summary>
        [Fact]
        public void 扫描器_标记引号区与注释区()
        {
            List<RawPlaceholderHit> hits = RawPlaceholderScanner.Scan(
                "a = @x AND b = '@y' AND c = \"@z\" AND d = `@w`"
                + " -- @line\n AND e = @v /* @block */");

            Assert.Equal(7, hits.Count);
            Assert.Equal("x", hits[0].Name);
            Assert.False(hits[0].InsideLiteral);

            Assert.Equal("y", hits[1].Name);
            Assert.True(hits[1].InsideLiteral);

            Assert.Equal("z", hits[2].Name);
            Assert.True(hits[2].InsideLiteral);

            Assert.Equal("w", hits[3].Name);
            Assert.True(hits[3].InsideLiteral);

            Assert.Equal("line", hits[4].Name);
            Assert.True(hits[4].InsideLiteral);

            Assert.Equal("v", hits[5].Name);
            Assert.False(hits[5].InsideLiteral);

            // 块注释在 @v 之后，顺序上它排在最后。
            Assert.Equal("block", hits[6].Name);
            Assert.True(hits[6].InsideLiteral);
        }

        /// <summary>双写引号（<c>''</c>）是转义，不是「串结束再开串」——串内命中仍应标成区内。</summary>
        [Fact]
        public void 扫描器_双写引号视为转义()
        {
            List<RawPlaceholderHit> hits = RawPlaceholderScanner.Scan("a = 'it''s @x' AND b = @y");

            Assert.Equal(2, hits.Count);
            Assert.Equal("x", hits[0].Name);
            Assert.True(hits[0].InsideLiteral);
            Assert.Equal("y", hits[1].Name);
            Assert.False(hits[1].InsideLiteral);
        }

        /// <summary>名字必须从字母/下划线起头（<c>@1</c> / <c>@</c> / <c>@.</c> 都不是占位符）。</summary>
        [Fact]
        public void 扫描器_只认标识符形态的名字()
        {
            Assert.Empty(RawPlaceholderScanner.Scan("a = @1"));
            Assert.Empty(RawPlaceholderScanner.Scan("a = @"));
            Assert.Empty(RawPlaceholderScanner.Scan("a = @.x"));
            Assert.Empty(RawPlaceholderScanner.Scan("a = @@x"));
            Assert.Equal("_a1", RawPlaceholderScanner.Scan("a = @_a1")[0].Name);
        }

        /// <summary>空 / null 片段不炸（守卫按「无命中」处理）。</summary>
        [Fact]
        public void 扫描器_空片段返回空列表()
        {
            Assert.Empty(RawPlaceholderScanner.Scan(null));
            Assert.Empty(RawPlaceholderScanner.Scan(""));
        }
    }
}
