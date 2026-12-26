// 停下这个网站。预算（main.bicep）到了就通知 action group，action group 再调用这个 Logic App。照 AIResumeSite 的做法，但只停这一个网站。
param location string
param siteName string

resource site 'Microsoft.Web/sites@2024-04-01' existing = {
  name: siteName
}

resource stop 'Microsoft.Logic/workflows@2019-05-01' = {
  name: '${siteName}-budget-stop'
  location: location
  identity: { type: 'SystemAssigned' }
  properties: {
    definition: {
      '$schema': 'https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#'
      contentVersion: '1.0.0.0'
      triggers: {
        manual: { type: 'Request', kind: 'Http', inputs: { schema: {} } }
      }
      actions: {
        Stop_site: {
          type: 'Http'
          runAfter: {}
          inputs: {
            method: 'POST'
            uri: '${environment().resourceManager}${substring(site.id, 1)}/stop?api-version=2024-04-01'
            authentication: { type: 'ManagedServiceIdentity', audience: environment().resourceManager }
          }
        }
      }
    }
  }
}

// Website Contributor，只对这个网站有效，动不了 albertdong 和别的东西
var websiteContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'de139f84-1756-47ae-9be6-808fbbe84772')

resource stopAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: site
  name: guid(site.id, stop.id, websiteContributor)
  properties: {
    roleDefinitionId: websiteContributor
    principalId: stop.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource actions 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: '${siteName}-budget-stop'
  location: 'global'
  properties: {
    enabled: true
    groupShortName: 'foodstop'
    logicAppReceivers: [
      {
        name: 'stop-site'
        resourceId: stop.id
        callbackUrl: listCallbackUrl('${stop.id}/triggers/manual', '2019-05-01').value
        useCommonAlertSchema: false
      }
    ]
  }
}

output actionGroupId string = actions.id
