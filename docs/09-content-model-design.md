# 内容模型设计：适应法规更新和过渡期共存

状态：**只做设计，没有实现，也不打算在这个项目里开发**（Albert，2026-12-26，见 decisions 第 75 条）。按真实的商业系统设计，经过一次评审后修改。

规则怎么从法规得来，见 `docs/08-regulation-driven-design.md`。这一份只讲 CMS 里的内容怎么存。以 Contentful 为例，其他 CMS 也适用。

## 1. 要解决什么问题
法规改了以后有过渡期，新旧两种标签可能同时在生产、同时在售。如果一个产品只有一套标签数据，就会有这些问题：

| 问题 | 例子 |
|---|---|
| 存不下两个版本 | 新标签的数值覆盖了旧的，但旧包装还在货架上 |
| 不知道按哪版法规做的 | 看到"每份 175 g"，不知道是错了，还是按旧参考量做的 |
| 草稿被长期占用 | 半年后才上线的文案存成草稿，编辑改个错字就把它提前发布了 |
| 找不全受影响的文案 | "low in sodium" 埋在正文里，没有关联 |

**目标**
1. 同一产品能有多个有效的标签版本，互不覆盖。
2. 每个标签版本在每段时间按哪些法规方案生产，都有记录。
3. 印出来的内容永远查得到原样。
4. 新内容可以提前准备，到日期再切换。
5. 过渡期延长时，不用逐个改产品。

## 2. 核心做法
**把"产品"拆成不变的产品、配方和标签版本，再单独记录每个标签什么时候、按哪些方案使用。**

法规一变，配方不变，标签也可能全变。下面用酸奶参考量的真实变化（2016 版 175 g，2022 版 115 g）举例。产品是虚构的，每 100 g 含糖 11.5 g，配料里加了糖，所以没有糖的豁免：

| | 旧标签 | 新标签 |
|---|---|---|
| 配方 | 相同 | 相同 |
| 每份 | 175 g | 115 g |
| 每份的糖 | 20 g | 13 g |
| 占每日值（100 g） | 20% | 13% |
| "高糖"标志（门槛 15%） | 需要 | 不需要 |

所以每份的数字不属于产品，也不属于配方，**属于某一版标签**。

**印了什么和怎么用，要分开存**：

| | 例子 | 能改吗 |
|---|---|---|
| 印了什么 `labelVersion` | 名称、数值、标志、宣传语 | 发布后不能改 |
| 怎么用 `labelUse` | 适用的方案、生产起止日期 | 会随时间变，每次变化留一条记录 |

放在一起就会冲突：停产时要填日期，换方案时要改关联，但标签已经锁定。

## 3. 总体结构
```mermaid
flowchart TD
  P[product<br/>不变的产品]
  P -->|defaultLabel| L2[labelVersion v2]
  L1[labelVersion v1] -->|product| P
  L2 -->|product| P
  L1 -->|formula| F[formulaVersion]
  L2 -->|formula| F
  U1[labelUse<br/>v1 的使用记录] -->|labelVersion| L1
  U2[labelUse<br/>v2 的使用记录] -->|labelVersion| L2
  U1 -->|regimes| R1[regime 旧方案]
  U2 -->|regimes| R2[regime 新方案]
  C[claim] -->|validForLabels| L2
  G[page] -->|products| P
  LC[labelCopy<br/>随标签变的正文] -->|page| G
  LC -->|labelVersion| L2
  M[promoCopy] -->|products| P
  G -.正文里引用.-> C
  M -.正文里引用.-> C
```

| 类型 | 是什么 | 谁维护 |
|---|---|---|
| `product` | 产品的身份 | 产品编辑 |
| `formulaVersion` | 一版配方 | 配方系统同步，只读 |
| `labelVersion` | 一版印出来的标签 | 标签负责人 |
| `labelUse` | 这版标签从哪天到哪天、按哪些方案生产 | 标签负责人；日期可由生产系统同步 |
| `regime` | 一套法规方案 | 规则系统同步，只读 |
| `claim` | 网页和文案里用的一句受限宣传语 | 编辑写文字，规则系统写检查结果 |
| `page` | 网页里不随标签变的部分 | 编辑 |
| `labelCopy` | 网页里随标签变的部分 | 编辑 |
| `promoCopy` | 有时间段的宣传文案 | 编辑 |

## 4. 各类型的字段
"双语"指英语和法语各填一份。日期、数字和关联不分语言，免得两种语言的有效期不同。

### 4.1 `product`
| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `sku` | Symbol，唯一 | 是 | |
| `name` | Symbol，双语 | 是 | 现在的名称。印在包装上的另存在 `labelVersion` |
| `category`、`market` | Symbol，固定选项 | 是 | `market` 例如 `CA` |
| `defaultLabel` | 关联 `labelVersion` | 否 | 网站默认显示的版本。没上市时为空 |

营养数值、配料、份量、参考量、标志和宣传语全部移走。

### 4.2 `formulaVersion`
| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `key` | Symbol，唯一 | 是 | 例如 `yogurt-90-f3` |
| `product` | 关联 `product` | 是 | |
| `ingredients` | Text，双语 | 是 | |
| `nutrientsPer100` | JSON | 是 | 每 100 g 或 100 mL，**取整前** |
| `per100Unit` | Symbol：`g`、`mL` | 是 | |
| `sourceSystemId` | Symbol | 是 | 配方系统里的编号 |

按每 100 g 存，份量变了才能重新计算。不要从标签上的数字倒推，因为已经取整过。

### 4.3 `labelVersion`
| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `key` | Symbol，唯一 | 是 | 例如 `yogurt-90-v2` |
| `product` | 关联 `product` | 是 | |
| `formula` | 关联 `formulaVersion` | 是 | |
| `printedName` | Symbol，双语 | 是 | 印出来的产品名称 |
| `servingSizeValue`、`servingSizeUnit` | Number、Symbol | 是 | |
| `referenceAmountItem` | Symbol | 是 | 例如 `D.15`。数值按方案查表，不手填 |
| `declaredNutrition` | JSON | 是 | 标签上印的数值，取整后 |
| `ingredientText` | Text，双语 | 是 | 印出来的配料表 |
| `allergenStatement` | Symbol，双语 | 否 | |
| `symbolPrinted` | Boolean | 是 | 有没有印营养标志 |
| `symbolNutrients` | Symbol 列表 | 否 | `SaturatedFat`、`Sugars`、`Sodium` |
| `printedClaims` | JSON | 是 | 包装正面印的宣传语：种类，加上英法原文。没有就是空列表 |
| `replaces` | 关联 `labelVersion` | 否 | 取代哪一版 |

**没有印标志，原因不写在标签上**，因为换了方案，原因就可能变。要看 `labelUse`：关联了 `frontSymbol` 类的方案，是检查过、不需要；没有关联，是当时没有采用这项要求。

**规矩**
- **这里只有印出来的内容，发布后不能改**，要改就建新版本。录入错误可以更正，要由负责人批准并写明原因。
- **名称和宣传语存原文，不关联 `product.name` 或 `claim`。** 那两处以后会改，一改，历史标签上"印过的字"也会跟着变。
- 旧版标签如果印错了，也要照实存印错的内容，不能改成"应该印的"。
- 印出来的内容不同，才建新版本。**内容相同、只换方案，就加一条 `labelUse`。**

### 4.4 `labelUse`
| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `key` | Symbol，唯一 | 是 | 例如 `yogurt-90-v2-u1` |
| `labelVersion` | 关联 `labelVersion` | 是 | |
| `regimes` | 关联多个 `regime` | 是 | 每类要求最多一个。没有采用的那一类不关联 |
| `producedFrom` | Date | 是 | 从哪天开始这样生产 |
| `producedTo` | Date | 否 | 空的表示还在生产 |
| `decidedBy` | Symbol | 是 | 谁决定用这些方案 |

- **换方案**：给旧记录填上 `producedTo`，再加一条新的。旧记录的方案不改。
- **停产**：只填 `producedTo`。
- 发布后，除了填写 `producedTo`，其他字段不能改。
- 同一个标签的几条记录，日期不能重叠。
- 停产后又恢复生产，也是加一条新的。

### 4.5 `regime`
| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `key` | Symbol，唯一 | 是 | 例如 `reference-amounts-2022` |
| `requirementGroup` | Symbol，固定选项 | 是 | `referenceAmounts`、`frontSymbol`、`claims` 等 |
| `market` | Symbol | 是 | |
| `validFrom` | Date | 是 | |
| `validTo` | Date | 否 | 空的表示没有结束日期 |
| `dateBasis` | Symbol：`production`、`import`、`sale`、`unknown` | 是 | 日期按什么算。原文没写清楚就是 `unknown`，交给法规专员 |
| `replacedBy` | 关联 `regime` | 否 | |

参考量表的真实例子，日期来自官方的存档页：

| `key` | `validFrom` | `validTo` |
|---|---|---|
| `reference-amounts-2016` | 2016-12-14 | 2025-12-31 |
| `reference-amounts-2022` | 2022-11-24 | 2027-12-31 |
| `reference-amounts-2024` | 2024-10-18 | 空 |

- **从 2024-10-18 到 2025-12-31，三个版本都可以用。** 所以不能设计成"旧的、新的"两个字段，数量要不受限制。
- **按要求分组**，因为不同要求的过渡期可以各自独立。营养标志指南就写明，几项修订的过渡安排互相独立，但同一项里的要求必须一起实施。只用一个"2026 年法规"字段表达不了。
- 门槛和法规原文不存在这里，只在规则系统保存。这里只存编辑和网站需要的日期和名称。

### 4.6 `claim`
只用于网页和宣传文案。包装上印的在 `labelVersion.printedClaims`。

| 字段 | 类型 | 谁写 | 说明 |
|---|---|---|---|
| `key` | Symbol，唯一 | 编辑 | |
| `text` | Symbol，双语 | 编辑 | 例如 "Low in sodium" |
| `subject` | Symbol，固定选项 | 编辑 | 例如 `LowInSodium` |
| `neutralText` | Symbol，双语 | 编辑 | 不能用时的替代文字，必填 |
| `validForLabels` | 关联多个 `labelVersion` | 规则系统 | 对哪些标签版本成立 |
| `checkedAt`、`ruleSetVersion` | Date、Symbol | 规则系统 | 什么时候、按哪版规则检查的 |

- `validForLabels` 只是**检查结果的副本**，给网站显示用，编辑不能改。正式的结论和依据在规则系统。规则版本过时，就当作没有检查过，显示 `neutralText`。
- 因为检查结果会不断更新，**`claim` 不能在发布后锁住**。这也是标签要自己存原文的原因。
- 包装上印的宣传语能不能用，由规则系统按 `printedClaims` 里的种类和 `labelUse` 的方案单独检查。位置也有影响：有的宣传语不能放在包装正面，但可以写在别处，所以不能用 `validForLabels` 代替。

### 4.7 `page` 和 `labelCopy`
**`page`**：`slug`、`pageType`、`title`（双语）、`products`、`body`（Rich text，双语）。只写不随标签变的内容，例如口味、做法、故事。

**`labelCopy`**

| 字段 | 类型 | 说明 |
|---|---|---|
| `page` | 关联 `page` | |
| `labelVersion` | 关联 `labelVersion` | |
| `body` | Rich text，双语 | 例如"每份 115 g，含钙……" |

同一个 `page` 和 `labelVersion` 只能有一条。没有随标签变的内容，就不用建。

**正文里的受限内容不直接写文字：**
- 宣传语用 Rich text 的内嵌条目引用 `claim`。
- 份量、营养数值从 `labelVersion` 读取，不手写。

编辑仍可能手写 "low sodium"，所以发布前还要扫描正文。

### 4.8 `promoCopy`
| 字段 | 类型 | 说明 |
|---|---|---|
| `headline`、`body` | 双语 | 引用 `claim` 的办法同上 |
| `products` | 关联多个 `product` | |
| `scope` | Symbol：`listed`、`category` | "我们所有的汤"选 `category` |
| `category` | Symbol | `scope` 是 `category` 时必填 |
| `channel` | Symbol | |
| `runsFrom`、`runsTo` | Date | 用来找这段时间内在售的标签版本 |

`scope` 是 `category` 时，新增一个汤，也要重新检查这条文案。

## 5. 完整的例子
沿用第 2 节的虚构酸奶。生产日期是假设的；旧标签在过渡期内提前采用了正面标志。

```json
[
  {
    "type": "product",
    "sku": "YOGURT-90",
    "name": { "en-CA": "Peach yogurt", "fr-CA": "Yogourt aux pêches" },
    "category": "yogurt",
    "market": "CA",
    "defaultLabel": "yogurt-90-v2"
  },
  {
    "type": "labelVersion",
    "key": "yogurt-90-v1",
    "product": "YOGURT-90",
    "formula": "yogurt-90-f3",
    "printedName": { "en-CA": "Peach yogurt", "fr-CA": "Yogourt aux pêches" },
    "servingSizeValue": 175,
    "servingSizeUnit": "g",
    "referenceAmountItem": "D.15",
    "declaredNutrition": { "sugarsGrams": 20, "sugarsPercentDailyValue": 20 },
    "symbolPrinted": true,
    "symbolNutrients": ["Sugars"],
    "printedClaims": []
  },
  {
    "type": "labelUse",
    "key": "yogurt-90-v1-u1",
    "labelVersion": "yogurt-90-v1",
    "regimes": ["reference-amounts-2016", "front-symbol-2022"],
    "producedFrom": "2024-03-01",
    "producedTo": "2025-11-30",
    "decidedBy": "label-owner"
  },
  {
    "type": "labelVersion",
    "key": "yogurt-90-v2",
    "product": "YOGURT-90",
    "formula": "yogurt-90-f3",
    "printedName": { "en-CA": "Peach yogurt", "fr-CA": "Yogourt aux pêches" },
    "servingSizeValue": 115,
    "servingSizeUnit": "g",
    "referenceAmountItem": "D.15",
    "declaredNutrition": { "sugarsGrams": 13, "sugarsPercentDailyValue": 13 },
    "symbolPrinted": false,
    "symbolNutrients": [],
    "printedClaims": [],
    "replaces": "yogurt-90-v1"
  },
  {
    "type": "labelUse",
    "key": "yogurt-90-v2-u1",
    "labelVersion": "yogurt-90-v2",
    "regimes": ["reference-amounts-2022", "front-symbol-2022"],
    "producedFrom": "2025-12-01",
    "producedTo": null,
    "decidedBy": "label-owner"
  }
]
```

v2 没有印标志，但它的 `labelUse` 关联了 `front-symbol-2022`，说明是检查过、不需要。

以后 v2 要换成 `reference-amounts-2024`，如果印的内容不用改，就给 `yogurt-90-v2-u1` 填上停产日期，再加一条 `yogurt-90-v2-u2`，v2 本身不动。

例子省略了配料、过敏原和其他营养素。两版用的是同一个配方 `yogurt-90-f3`。

## 6. 哪些版本算"在售"
`labelUse.producedTo` 只表示停产，**不表示卖完**。"在售"按这个顺序判断：
1. 库存或销售系统有数据，就用它。
2. 没有的话，用停产日加保质期估算，并标明是估算。
3. 都没有，就当作仍在售。宁可多显示旧版。

"在售"不等于"合法"。旧标签能不能继续卖，要看 `regime.dateBasis` 和原文。例如营养标志指南写明，2026-01-01 以前生产、进口或在零售处包装的产品可以继续卖。

## 7. 新旧共存时，网站显示什么
| 内容 | 做法 |
|---|---|
| 营养表、配料、标志 | 显示 `defaultLabel`，另有"我的包装不一样"，可查看其他在售版本 |
| **过敏原** | 在售版本之间有任何不同，**全部明显显示**，不能藏在链接后面 |
| 产品页的宣传语 | 对所有在售版本都成立才显示，否则显示 `neutralText` |
| 整个类别的宣传语 | 类别里每个产品的每个在售版本都成立才显示 |
| 促销文案 | 按 `runsFrom` 到 `runsTo` 之间的在售版本检查 |

宣传语取最严的，是因为网页无法知道顾客手里是哪一版。

**找不到资料时**：没有 `defaultLabel` 就不显示营养表；宣传语没有检查结果就显示 `neutralText`。不能显示猜测的内容。

## 8. 怎么切换到新标签
```mermaid
flowchart LR
  A[从 v1 复制出 v2] --> B[规则系统检查]
  B --> C[人批准]
  C --> D[发布 v2 和 labelCopy<br/>网站仍显示 v1]
  D --> E[到日期，再检查一次]
  E --> F[把 defaultLabel 改成 v2 并发布]
  F --> G[v1 售完后归档]
```

1. **复制**：系统按新方案和配方重新算出数值。印出来的内容有不同，就从 v1 复制出 v2；**没有不同，就只加一条 `labelUse`，下面的步骤都不用做**。
2. **批准后提前发布 v2**。它是独立的条目，不占用 v1 的草稿。开始生产时，给 v1 的 `labelUse` 填上停产日期，给 v2 加一条。
3. **到日期再检查一次**，因为法规日期或配方可能又变了。
4. **切换只改 `product.defaultLabel` 一个字段**。营养表、标志和 `labelCopy` 都跟着它走，不会一半新、一半旧。
5. **退回**：把 `defaultLabel` 改回 v1 即可。

**要注意**
- 发布后，拿到读取 token 的人就能通过 API 看到 v2。要保密的，临近日期再发布。
- 网站有缓存，切换后要清掉缓存，再读取一次确认。
- 切换日按企业所在时区，要写明时区。
- 纸质包装要提前印刷，截止日期要按印刷和库存单独倒推，不能用网页的切换日。

### 为什么不直接用 CMS 的定时功能
| 办法 | 问题 |
|---|---|
| Contentful [定时发布](https://www.contentful.com/help/scheduled-publishing/) | 同一条目的草稿仍被占用；[价格页](https://www.contentful.com/pricing/)把它列在付费版 |
| Contentful [Timeline](https://www.contentful.com/help/timeline/) | [介绍](https://www.contentful.com/blog/introducing-timeline/)说面向 Premium 客户；[开始日期最多提前 4 个月](https://www.contentful.com/help/timeline/create-a-release/)；改了现在的版本，未来版本不会跟着更新 |

它们管的是"什么时候发布"，不能表示"两个标签同时有效"。可以用定时功能来触发第 4 步，但不能代替 `labelVersion`。以上是 2026-12-26 查到的，使用前要再核对。

## 9. 发布前的检查
CMS 自带的验证基本只看单个字段。涉及多个字段或条目的，由外部服务检查：

| # | 检查 | 不通过时 |
|---|---|---|
| 1 | `producedFrom` 不晚于 `producedTo`；同一标签的几条 `labelUse` 不重叠 | 拒绝 |
| 2 | `defaultLabel` 属于这个产品，而且已经发布 | 拒绝 |
| 3 | `labelUse` 里每类要求最多一个 `regime`；那段日期必须采用的一类不能缺 | 拒绝 |
| 4 | 生产日期在方案的有效期内；`dateBasis` 是 `unknown` 时 | 拒绝；交给专员 |
| 5 | `symbolPrinted` 为真时，`symbolNutrients` 不为空；为假时必须为空 | 拒绝 |
| 6 | 印出的数值等于配方按份量计算并取整的结果 | 交给人，官方有时允许不止一种算法 |
| 7 | 英语和法语都填了，数字相同 | 拒绝 |
| 8 | `printedClaims` 按 `labelUse` 的方案成立 | 新标签拒绝；旧标签报告问题 |
| 9 | 正文里没有手写的宣传语 | 交给人 |
| 10 | 已发布的 `labelVersion` 被修改；`labelUse` 除了填写 `producedTo` 以外被修改 | 报警，恢复原样。批准过的更正除外 |

只在编辑界面里检查不够，因为 API 可以绕过。最后一关放在网站构建或发布服务里，不通过就不上线。

## 10. 权限
| 角色 | `product`、`page`、`promoCopy` | `labelVersion`、`labelUse` | `regime`、`formulaVersion` | `claim` 的检查结果 |
|---|---|---|---|---|
| 编辑 | 改、发布 | 看 | 看 | 看 |
| 标签负责人 | 改 `defaultLabel` | 建、发布 | 看 | 看 |
| 规则系统 | 看 | 看 | 同步 `regime` | 写 |
| 配方系统 | 看 | 看 | 同步 `formulaVersion` | 看 |
| AI agent | 提草稿 | 提草稿 | 看 | 看 |

- `defaultLabel` 会改变整个产品页，所以编辑不能改。
- 字段级的权限不一定每个付费方案都有，**选方案前要核实**。没有的话，把 `defaultLabel` 移到单独的条目，再按类型控制。

## 11. 不放进 CMS 的
| 不放 | 放哪里 | 原因 |
|---|---|---|
| "是否合格"和依据 | 规则系统 | 法规或日期一变就过时。CMS 里只有给网站用的副本 |
| 门槛、每日值、法规原文 | 规则系统 | 只保存一份 |
| 批准记录 | 规则系统的数据库 | 编辑能改 CMS，不能作为可靠证据 |
| 库存数量 | 库存系统 | 变化太快 |

## 12. 法规再变时，要改什么
| 变化 | 模型 | 内容 |
|---|---|---|
| 过渡期延长或缩短 | 不变 | 只改 `regime.validTo`，再检查受影响的标签 |
| 门槛、每日值、参考量改变 | 不变 | 加一个 `regime`。印的内容要改的加 `labelVersion`；不用改的只加 `labelUse` |
| 宣传语的条件改变 | 不变 | 重新检查，更新 `validForLabels` |
| 新增一种标示 | 给 `labelVersion` 加**选填**字段 | 旧版本留空；当时有没有这项要求，看 `labelUse` 的方案 |
| 取消一种标示 | 停止使用字段，不删除 | 旧版本保留原值 |
| 新规则已公布但还没生效 | 不变 | 可以先建 `regime` 和 `labelVersion`，不加 `labelUse`，也不切换 |

新字段先设为选填，确认旧内容都处理好以后，再由检查服务要求新版本必须填写。

**常用的查询**

| 问题 | 怎么查 |
|---|---|
| 哪些标签还在用旧方案 | 找关联到这个 `regime`、而且 `producedTo` 为空的 `labelUse` |
| 哪些会超过期限 | 关联到这个 `regime` 的 `labelUse` 里，`producedTo` 为空或晚于 `validTo` 的 |
| 某天生产的包装印了什么 | 找日期包含那一天的 `labelUse`，再看它的 `labelVersion` |
| 哪些文案用了这句宣传语 | 找关联到这个 `claim` 的条目 |

JSON 字段不适合用来筛选。需要按营养数值或包装上的宣传语找产品时，在规则系统里查。

## 13. 从旧模型迁移
适用于原来所有数据都在 `product` 里的情况。

1. **只加不删**：建立新类型，旧字段保留。
2. **建 `regime`**，由规则系统写入。
3. **每个产品生成一个 v1**：把现有标签数据搬进 `labelVersion`，名称和宣传语存成原文。
4. **由人确认 v1 用的是哪套方案和生产日期**，确认后才建 `labelUse`。查不到的先不建，列入待确认清单，不能默认是最新版。
5. **配方从配方系统取**，不从标签数值倒推。
6. **正文里的宣传语**：模型找出并建议换成 `claim`，人确认。
7. **两套同时读**，比较网页显示是否相同。
8. 网站改读新模型，稳定以后再删旧字段。

先迁移一个类别，走完一次切换，再做其他的。

**完成标准**

| 指标 | 标准 |
|---|---|
| 产品有 v1，数值和旧字段相同 | 100% |
| 迁移前后网页显示不同，又没有解释 | 0 |
| 没有 `labelUse`，又没有列入待确认清单 | 0 |
| 切换和退回各演练一次 | 通过 |

## 14. 代价和简化
代价是条目变多。1,000 个产品、平均 2 版标签，光标签就有 2,000 条，使用记录至少也有 2,000 条，还要算上配方和正文，要核对 CMS 的条目上限和价格。编辑也更复杂，所以要有"复制新版本"的工具和按产品汇总的页面。

| 情况 | 可以先做的 |
|---|---|
| 产品少，法规几年才变一次 | 只加 `labelVersion`、`labelUse` 和 `regime` |
| 宣传语经常出错 | 再加 `claim` |
| 配方和标签由不同部门管理 | 再加 `formulaVersion` |
| 网页正文常写份量和数值 | 再加 `labelCopy` |

**这三个不能省**，没有它们就表达不了新旧共存。

## 15. 没有选的办法
| 办法 | 没选的原因 |
|---|---|
| 给 `product` 加 `effectiveFrom`、`effectiveTo` | 仍然只有一套数据，不能共存 |
| 加 `currentLabel`、`futureLabel` 两组字段 | 最多两版，参考量表已经出现过三版并存 |
| 把方案和生产日期放在 `labelVersion` 上 | 标签锁定以后，停产和换方案都没法记录 |
| 标签关联 `claim`，不存原文 | `claim` 一改，历史标签也跟着变 |
| 每版标签复制一个 `product` | SKU、网页和文案的关联都会重复 |
| 用 CMS 的环境存未来版本 | 环境是给开发和测试用的，合并内容麻烦 |
| 靠 CMS 的历史版本 | 只能看过去，不能让两版同时有效 |

## 16. 局限和还没决定的
**局限**
- 由 AI 起草，没有在真实的 CMS 里建过，也没有食品法规专家或内容编辑看过。
- 只考虑了一个国家。同一产品在多国销售时，`labelVersion` 也要按市场区分。

**动手前要回答**
1. 网站默认显示新标签，还是库存最多的那一版？
2. 旧包装卖完由哪个系统确认？
3. 包装改版时条码会不会变？如果会，条码应该放在 `labelVersion`。
4. 组合装和多口味装怎么存？这份设计没有包括。
5. 旧标签的内容要保留多久？由法律部门决定。
