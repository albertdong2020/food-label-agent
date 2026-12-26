// 网站：.NET 是主容器，Python 是 sidecar。用现有的 B1 计划，不改它，也不改 albertdong。由 setup.ps1 运行。
param location string
param planName string
param siteName string
param image string

@description('只有这个公网 IP 能打开网站。空的：所有人都能打开。')
param allowedIp string

param contentfulSpaceId string

@secure()
@description('只能读已发布的内容。')
param contentfulDeliveryToken string

@description('登录用的应用和 Albert 的账号的编号。空的：线上没有登录，也不能写 Contentful。')
param ownerClientId string
param ownerObjectId string
@secure()
param contentfulManagementToken string

param openAiName string

resource plan 'Microsoft.Web/serverfarms@2024-04-01' existing = {
  name: planName
}

resource site 'Microsoft.Web/sites@2024-04-01' = {
  name: siteName
  location: location
  kind: 'app,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    clientAffinityEnabled: false
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet FoodLabel.McpServer.dll'
      alwaysOn: true
      numberOfWorkers: 1 // 访客的数据在内存里，只能有一个
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
      ipSecurityRestrictionsDefaultAction: empty(allowedIp) ? 'Allow' : 'Deny'
      ipSecurityRestrictions: empty(allowedIp) ? [] : [
        { name: 'albert', action: 'Allow', priority: 100, ipAddress: '${allowedIp}/32' }
      ]
      scmIpSecurityRestrictionsUseMain: false // 发布用的入口不按 IP 限制，要登录 Azure 才能用
      appSettings: concat([
        { name: 'Site__Public', value: 'true' }
        { name: 'AllowedHosts', value: '${siteName}.azurewebsites.net;127.0.0.1;localhost' } // 后两个给 Python 连 /mcp 用
        { name: 'Limits__Folder', value: '/home/data/usage' } // 重启后还在，当天的用量不会从 0 算起
        { name: 'Contentful__SpaceId', value: contentfulSpaceId }
        { name: 'Contentful__DeliveryToken', value: contentfulDeliveryToken }
        { name: 'AzureOpenAI__Endpoint', value: 'https://${openAiName}.openai.azure.com/' }
        { name: 'AGENT_OPENAI_ENDPOINT', value: 'https://${openAiName}.openai.azure.com/' }
      ], empty(ownerClientId) ? [] : [
        { name: 'Owner__TenantId', value: tenant().tenantId }
        { name: 'Owner__ClientId', value: ownerClientId }
        { name: 'Owner__ObjectId', value: ownerObjectId }
        { name: 'Contentful__ManagementToken', value: contentfulManagementToken }
        { name: 'Proposals__Folder', value: '/home/data/proposals' } // 重启后还能撤销
      ])
    }
  }

  // 不用发布密码，只有登录了 Azure 的人才能发布
  resource ftp 'basicPublishingCredentialsPolicies' = {
    name: 'ftp'
    properties: { allow: false }
  }
  resource scm 'basicPublishingCredentialsPolicies' = {
    name: 'scm'
    properties: { allow: false }
  }

  // 两个程序写到屏幕上的日志，留 7 天。/privacy/ 上写了这个天数，要改就两边一起改。查看：az webapp log tail
  resource logs 'config' = {
    name: 'logs'
    properties: {
      httpLogs: { fileSystem: { enabled: true, retentionInDays: 7, retentionInMb: 35 } }
    }
  }

  resource agent 'sitecontainers@2024-11-01' = {
    name: 'agent'
    properties: {
      image: image
      isMain: false
      authType: 'Anonymous' // 公开的镜像，不用密码
      targetPort: '8000'
      inheritAppSettingsAndConnectionStrings: false // 默认会把全部设置传过去，包括 Contentful 的 token
      environmentVariables: [
        // value 填的是上面设置的名称，不是值
        { name: 'AZURE_OPENAI_ENDPOINT', value: 'AGENT_OPENAI_ENDPOINT' }
      ]
    }
  }
}

output principalId string = site.identity.principalId
