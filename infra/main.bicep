// 网站、调用模型的权限、预算到了自动停站。用现有的资源组、计划和 Azure OpenAI。由 setup.ps1 运行。
targetScope = 'subscription'

param location string
param resourceGroupName string
param planName string
param siteName string
param image string
param allowedIp string
param contentfulSpaceId string
@secure()
param contentfulDeliveryToken string

@description('登录用的应用和 Albert 的账号的编号。空的：线上没有登录，也不能写 Contentful。')
param ownerClientId string
param ownerObjectId string
@secure()
param contentfulManagementToken string

param openAiName string
param openAiResourceGroupName string

@description('收预算邮件的地址。')
param email string

resource group 'Microsoft.Resources/resourceGroups@2024-03-01' existing = {
  name: resourceGroupName
}

module site 'site.bicep' = {
  name: '${siteName}-site'
  scope: group
  params: {
    location: location
    planName: planName
    siteName: siteName
    image: image
    allowedIp: allowedIp
    contentfulSpaceId: contentfulSpaceId
    contentfulDeliveryToken: contentfulDeliveryToken
    ownerClientId: ownerClientId
    ownerObjectId: ownerObjectId
    contentfulManagementToken: contentfulManagementToken
    openAiName: openAiName
  }
}

module openAiAccess 'openai-access.bicep' = {
  name: '${siteName}-openai-access'
  scope: resourceGroup(openAiResourceGroupName)
  params: {
    openAiName: openAiName
    principalId: site.outputs.principalId
  }
}

module budgetStop 'budget-stop.bicep' = {
  name: '${siteName}-budget-stop'
  scope: group
  params: {
    location: location
    siteName: siteName
  }
  dependsOn: [ site ]
}

// 算的是整个订阅，两个网站和 eval 都在内。$40 先停这个网站，$50 才停 albertdong（它自己的预算）。
// 账单会晚几小时到一天，短期靠程序里每天的 token 上限。
resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: '${siteName}-monthly'
  properties: {
    category: 'Cost'
    amount: 40
    timeGrain: 'Monthly'
    timePeriod: { startDate: '2026-12-01T00:00:00Z' } // Azure 不允许以后再改
    notifications: {
      stop: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Actual'
        contactEmails: [ email ]
        contactGroups: [ budgetStop.outputs.actionGroupId ]
      }
    }
  }
}
