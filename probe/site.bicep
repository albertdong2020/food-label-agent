// 第 7a 步的试验网站：.NET 是主容器，Python 是 sidecar。用现有的 B1 计划，不改它，也不改 albertdong。由 setup.ps1 运行。
param location string = resourceGroup().location
param planName string
param siteName string
param image string

@description('只有这个公网 IP 能打开网站。')
param allowedIp string

param openAiName string
param openAiResourceGroupName string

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
      appCommandLine: 'dotnet FoodLabel.Probe.dll'
      alwaysOn: true
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
      httpLoggingEnabled: true // 查看：az webapp log tail
      logsDirectorySizeLimit: 35
      ipSecurityRestrictionsDefaultAction: 'Deny'
      ipSecurityRestrictions: [
        { name: 'albert', action: 'Allow', priority: 100, ipAddress: '${allowedIp}/32' }
      ]
      scmIpSecurityRestrictionsUseMain: false // 发布用的入口不按 IP 限制，要登录 Azure 才能用
      appSettings: [
        { name: 'AzureOpenAI__Endpoint', value: 'https://${openAiName}.openai.azure.com/' }
        { name: 'Probe__OnlyForDotNet', value: 'only-for-dotnet-${uniqueString(resourceGroup().id, siteName)}' } // 不是密钥，用来看设置会不会传给 Python
        { name: 'AGENT_OPENAI_ENDPOINT', value: 'https://${openAiName}.openai.azure.com/' }
      ]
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

  resource agent 'sitecontainers@2024-11-01' = {
    name: 'agent'
    properties: {
      image: image
      isMain: false
      authType: 'Anonymous' // 公开的镜像，不用密码
      targetPort: '8000'
      inheritAppSettingsAndConnectionStrings: false // 默认会把全部设置传过去
      environmentVariables: [
        // value 填的是上面设置的名称，不是值
        { name: 'AZURE_OPENAI_ENDPOINT', value: 'AGENT_OPENAI_ENDPOINT' }
      ]
    }
  }
}

module openAiAccess 'openai-access.bicep' = {
  name: '${siteName}-openai-access'
  scope: resourceGroup(openAiResourceGroupName)
  params: {
    openAiName: openAiName
    principalId: site.identity.principalId
  }
}
