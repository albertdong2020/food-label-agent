# 第 4 阶段设计：MCP server

状态：**草稿，等 Albert 审核**（2026-12-25）。

## 1. 要做到什么
用 .NET 写一个单独运行的 MCP server，让任何 agent（Claude Code，以后是 LangGraph）能读产品、查规则、查规范、提出修改建议。**agent 不能批准，也不能直接写入 Contentful。**

## 2. 提供给 agent 的工具
| 工具 | 做什么 | 改动数据吗 |
|---|---|---|
| `list_products` | 列出产品 | 否 |
| `get_product_content` | 一个产品的全部内容：产品数据、页面、宣传文案，英法双语 | 否 |
| `check_label_rules` | 用第 1 阶段的代码算标志和钠的宣传语，返回结论、规则编号、条款号和原文 | 否 |
| `search_regulations` | 用第 3 阶段的向量检索找规范段落 | 否 |
| `propose_change` | 对某个字段提出修改建议，存为"待批准" | 只写 server 自己的记录，不碰 Contentful |
| `get_proposal` | 查看一条建议的状态 | 否 |

- **没有"批准"和"写入"这两个工具。**
- `propose_change` 只接受文字字段，而且引用的规范原文必须能逐字找到，否则拒绝。数字和营养数据不让改。
- 答案文件 `data/expected` 不在 server 能读到的范围里。

## 3. 批准怎么走
```mermaid
flowchart LR
  A[agent] -->|propose_change| S[MCP server<br/>待批准的建议]
  H[人] -->|单独的网址，加上批准人的密钥| S
  S -->|只写被批准的那一处，存为草稿| C[Contentful]
```
- 批准是一个普通的 HTTP 接口，不是 MCP 工具，需要一个 **agent 拿不到的密钥**。第 7 阶段部署时换成正式登录。
- 建议里记下原来的文字和 Contentful 的版本号。批准时如果内容已经被别人改过，就拒绝写入，要重新提建议。
- 一条建议只能批准一次。批准后不能再改内容。
- 写入后存为草稿，不发布。可以撤销，恢复成原来的文字。

## 4. 密钥
- 读 Contentful 用只读的 Delivery token；只有写入时才用 CMA token。
- Azure OpenAI 用 Entra ID，本机用 `az login` 的身份。
- 密钥只在 server 的环境变量里，不写进 `.mcp.json`，也不返回给 agent。

## 5. 技术
- `ModelContextProtocol.AspNetCore`，2.x 稳定版，动手时再固定具体版本。
- 走 HTTP，单独运行。这样 server 和 agent 是两个程序，"没有批准就不能写入"才靠得住。

## 6. 通过标准（写代码之前定好）
1. Claude Code 能连上，列出上面 6 个工具，并能成功调用读取类的工具。
2. 40 个产品经过 `check_label_rules`，结果和直接调用规则代码完全一致。
3. **未经批准的写入为 0**。测试至少包括：没有密钥、密钥错误、同一条批准两次、建议不存在、内容已被别人改过。
4. 引用的原文找不到时，`propose_change` 拒绝。
5. 在真实的 Contentful 上试一次：批准后只有那一个字段变了，存为草稿，已发布的版本不变；撤销后恢复原文。
6. 日志和返回给 agent 的内容里没有密钥。
