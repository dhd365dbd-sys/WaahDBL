using System;
using System.Data;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// D227：存储过程参数的<b>声明</b>（OUT / INOUT 的 <c>DbType</c> 与 <c>Size</c>）。
    /// <para>
    /// 为什么这些必须在<b>构建期</b>拦：输出参数没有「值」可供 ADO.NET 推断，
    /// <c>DbType</c> / <c>Size</c> 是驱动分配输出缓冲区的唯一依据。缺失时的症状五引擎真库实测为：
    /// SQL Server 绑参阶段就抛 <c>Size 属性具有无效大小值 0</c>；Oracle 更隐蔽 ——
    /// <b>过程体里写值时</b>才抛 <c>ORA-06502 字符串缓冲区太小</c>，或干脆回写空值；
    /// PostgreSQL 恰好能自行推断，所以这个缺陷长期只在两家暴露。
    /// </para>
    /// <para>
    /// 本类只覆盖「构建期判据」（零依赖，不建连接）；「修好之后到底能不能跑」由真库用例证明。
    /// </para>
    /// </summary>
    public class ProcParameterDeclarationTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(
                supportsMultiTableDml: true,
                supportsProcOutParameter: true,
                supportsStoredProcedure: true);
            return new WaahDBLContext(options);
        }

        // ─────────────────── OUT：变长类型必须给 size ───────────────────

        [Fact]
        public void Out字符串_未给size_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").Out<string>("@text");
                });

                // 报文要写清「为什么」和「两家的具体症状」，否则用户换个库试会以为是自己写错了。
                Assert.Contains("Size", ex.Message);
                Assert.Contains("ORA-06502", ex.Message);
                Assert.Contains("Size 属性具有无效大小值 0", ex.Message);

                // 并说明「没有安全默认值」—— 这条是本次真库实测的结论：
                // SQL Server 接受 Size=-1（MAX），Oracle 抛 ArgumentOutOfRangeException。
                Assert.Contains("-1", ex.Message);

                Assert.Equal("存储过程 OUT 参数", ex.Feature);
            }
        }

        [Fact]
        public void Out字节数组_未给size_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").Out<byte[]>("@blob");
                });

                Assert.Contains("字节数组", ex.Message);
                Assert.Contains("Size", ex.Message);
            }
        }

        [Fact]
        public void Out字符串_给了size_放行()
        {
            // 判据只拦「没给 size」，不拦类型本身 —— 给了长度就该过。
            using (WaahDBLContext db = CreateContext())
            {
                db.Ado.Proc("usp_x").Out<string>("@text", 50);
            }
        }

        // ─────────────────── OUT：类型必须可声明 ───────────────────

        [Fact]
        public void Out非白名单类型_构建期否决并指路逃生舱()
        {
            // object 没有对应的 DbType —— 猜一个（比如 String）就是「静默转坏值」。
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").Out<object>("@x");
                });

                Assert.Contains("映射不到公共 DbType", ex.Message);
                Assert.Contains("Out(名字, DbType.…", ex.Message);
                Assert.Equal("存储过程 OUT 参数", ex.Feature);
            }
        }

        [Fact]
        public void Out可空值类型_按非空类型声明()
        {
            // int? 的输出参数应当按 Int32 声明（Nullable 只是「值可能为 null」，不影响缓冲区形态）。
            using (WaahDBLContext db = CreateContext())
            {
                db.Ado.Proc("usp_x").Out<int?>("@total");
            }
        }

        [Fact]
        public void Out显式DbType_放行()
        {
            // 逃生舱：泛型映射不到时的明路。
            using (WaahDBLContext db = CreateContext())
            {
                db.Ado.Proc("usp_x").Out("@x", DbType.Int32);
            }
        }

        // ─────────────────── INOUT ───────────────────

        [Fact]
        public void InOut值为null_构建期否决()
        {
            // INOUT 有值可看才能推类型；null 时没有 —— 猜一个类型就是静默错。
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").InOut("@text", null);
                });

                Assert.Contains("无法确定类型", ex.Message);
                Assert.Contains("值为 null", ex.Message);
                Assert.Equal("存储过程 INOUT 参数", ex.Feature);
            }
        }

        [Fact]
        public void InOut字符串_未给size_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").InOut("@text", "abc");
                });

                Assert.Contains("必须给出 size", ex.Message);
            }
        }

        [Fact]
        public void InOut字符串_给了size_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Ado.Proc("usp_x").InOut("@text", "abc", 50);
            }
        }

        [Fact]
        public void InOut整数_从值的类型推断_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Ado.Proc("usp_x").InOut("@total", 7);
            }
        }

        // ─────────────────── IN：显式类型逃生舱 ───────────────────

        [Fact]
        public void In值为null且无DbType_放行_交由驱动推断()
        {
            // 这里<b>不</b>拦：输入参数至少可以在别处（别的参数 / 过程签名）拿到上下文，
            // 且既有调用方大量依赖「In(name, null)」。想说得更准就用带 DbType 的重载。
            using (WaahDBLContext db = CreateContext())
            {
                db.Ado.Proc("usp_x").In("@p", null);
            }
        }

        [Fact]
        public void In带DbType_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Ado.Proc("usp_x").In("@p", null, DbType.Int32);
            }
        }
    }
}
