// ============================================================================================
// Stage 3 of 3 - Event Grid: storage account system topic + subscription that calls the
// OnBlobCreated function for every new blob in the "uploads" container (requirement 3).
// Run AFTER the function code is deployed: Azure checks that the target function exists.
// ============================================================================================

@allowed([ 'northeurope' ])
param location string = 'northeurope'

param storageAccountName string
param functionAppName string
param uploadsContainer string = 'uploads'
param functionName string = 'OnBlobCreated'

var blobDataContributor = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storageAccountName
}

resource func 'Microsoft.Web/sites@2024-04-01' existing = {
  name: functionAppName
}

// System topic = the storage account's own event source. Its managed identity writes dead letters.
resource topic 'Microsoft.EventGrid/systemTopics@2022-06-15' = {
  name: '${storageAccountName}-events'
  location: location
  identity: { type: 'SystemAssigned' }
  properties: {
    source: storage.id
    topicType: 'Microsoft.Storage.StorageAccounts'
  }
}

resource topicWritesDeadLetters 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, topic.id, blobDataContributor)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', blobDataContributor)
    principalId: topic.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource subscription 'Microsoft.EventGrid/systemTopics/eventSubscriptions@2022-06-15' = {
  parent: topic
  name: 'uploads-to-function'
  properties: {
    // "AzureFunction" destination: Event Grid calls the function directly, no webhook URL or key.
    destination: {
      endpointType: 'AzureFunction'
      properties: {
        resourceId: '${func.id}/functions/${functionName}'
        maxEventsPerBatch: 1
        preferredBatchSizeInKilobytes: 64
      }
    }
    eventDeliverySchema: 'EventGridSchema'
    filter: {
      includedEventTypes: [ 'Microsoft.Storage.BlobCreated' ]
      subjectBeginsWith: '/blobServices/default/containers/${uploadsContainer}/blobs/'
      // Only completed writes (one event per file); ignores e.g. intermediate PutBlock calls.
      advancedFilters: [
        {
          operatorType: 'StringIn'
          key: 'data.api'
          values: [ 'PutBlob', 'PutBlockList', 'CopyBlob', 'FlushWithClose' ]
        }
      ]
    }
    // Error handling: retry with back-off, then dead-letter the event (blob) instead of losing it.
    retryPolicy: {
      maxDeliveryAttempts: 10
      eventTimeToLiveInMinutes: 1440
    }
    deadLetterWithResourceIdentity: {
      identity: { type: 'SystemAssigned' }
      deadLetterDestination: {
        endpointType: 'StorageBlob'
        properties: {
          resourceId: storage.id
          blobContainerName: 'eventgrid-deadletter'
        }
      }
    }
  }
  dependsOn: [ topicWritesDeadLetters ]
}

output systemTopicName string = topic.name
output subscriptionName string = subscription.name
