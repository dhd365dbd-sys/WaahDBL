using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b>临时表建到一半失败：不能留下半成品</b>（P37 ①）。
    /// <para>
    /// <c>Create()</c> 的顺序是"建表 → 逐条建索引"。如果 <c>CREATE TABLE</c> 成功、
    /// 第 N 条 <c>CREATE INDEX</c> 失败，表<b>已经在库里</b>，而名册已撤、Context 也没登记 ——
    /// 原实现只在 catch 里 <c>MarkDropped</c> 就重抛，这张表没有任何机制会清理它：
    /// </para>
    /// <list type="bullet">
    /// <item>Oracle：GTT 是 schema 里的<b>持久对象</b> → 永久残留 <c>TMP_</c> 表；</item>
    /// <item>其余四家：会话级，但<b>连接池复用时会话不断</b> → 同名重建撞"对象已存在"。</item>
    /// </list>
    /// <para>
    /// <b>怎么构造"部分失败"</b>：同一个索引名声明两次 —— 第一条 <c>CREATE INDEX</c> 成功，
    /// 第二条同名必然失败（五家都报 "already exists"）。这是唯一不需要改库就能稳定复现的方式。
    /// </para>
    /// </summary>
    public class TempTablePartialFailureTests
    {
        [RealDbFact(DbEngine.Sqlite)]
        public void 建索引失败_表必须被清掉()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite, delegate
            {
            }))
            {
                // 同名索引：第一条成功、第二条失败 → Create() 抛
                Assert.ThrowsAny<Exception>(delegate
                {
                    db.TempTable<VerifyRow>("partial_fail")
                        .Index("ix_same_name", r => r.Id)
                        .Index("ix_same_name", r => r.Name)
                        .Create();
                });

                // ★ 关键断言：表已经被清干净 → 同名重建应当成功。
                //   没清的话这里会抛 "table already exists"（正式驱动）或残留一个空表。
                using (TempTable<VerifyRow> again = db.TempTable<VerifyRow>("partial_fail").Create())
                {
                    Assert.NotNull(again);
                    Assert.NotNull(again.Slot);
                }
            }
        }

        [RealDbFact(DbEngine.Sqlite)]
        public void 建表本身失败_不删别人的同名表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite, delegate
            {
            }))
            {
                // 先正常建一张，并写入数据
                using (TempTable<VerifyRow> first = db.TempTable<VerifyRow>("keep_me").Create())
                {
                    db.InsertInto<VerifyRow>(first).Values(new List<VerifyRow>
                    {
                        new VerifyRow { Id = 1, Name = "KEEP" }
                    }).Execute();

                    // 同名再建 → CREATE TABLE 失败（表已存在）
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.TempTable<VerifyRow>("keep_me").Create();
                    });

                    // ★ 关键断言：第一张表必须还在、数据还在。
                    //   这条防的是"catch 里无条件 DROP"——那会把别人的表删掉，
                    //   把"失败"变成"更大的伤口"（P37 第一版就踩了这个坑）。
                    Assert.Equal("KEEP", db.From<VerifyRow>(first)
                        .Where(r => r.Id == 1).Select(r => r.Name).First());
                }
            }
        }
    }
}
