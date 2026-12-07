#pragma warning disable 1587
/**
 * Copyright 2024-2026 Wingify Software Pvt. Ltd.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *    http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
#pragma warning restore 1587

using System;
using System.Collections.Generic;
using System.Threading.Channels;
using System.Threading.Tasks;
using WingifyFmeSdk.Interfaces.Batching;
using WingifyFmeSdk.Packages.NetworkLayer.Models;
using WingifyFmeSdk.Packages.NetworkLayer.Manager;
using WingifyFmeSdk.Services;
using WingifyFmeSdk.Utils;
using WingifyFmeSdk.Packages.Logger.Core;
using WingifyFmeSdk.Packages.Logger.Enums;
using WingifyFmeSdk.Enums;
using ConstantsNamespace = WingifyFmeSdk.Constants;


namespace WingifyFmeSdk.Packages.NetworkLayer.Client
{
    /// <summary>
    /// Channel configuration for queuing POST requests.
    /// Uses a bounded channel (fixed capacity). When full, drops oldest items (DropOldest) to prevent blocking.
    ///
    /// IMPORTANT:
    /// - The channel is created lazily (first access to <see cref="Channel"/>).
    /// - Capacity can be configured via <see cref="Initialize(int?)"/>, but only BEFORE the channel is created.
    /// </summary>
    public static class PostRequestChannel
    {
        private static readonly object _lock = new object();
        private static Channel<QueuedPostRequest> _channel;
        private static int _capacity = ConstantsNamespace.Constants.DEFAULT_MAX_REQUEST_QUEUE_CAPACITY;

        /// <summary>
        /// Sets the POST request queue capacity.
        /// This only takes effect if called before the channel is created.
        ///
        /// Once something starts sending events, the channel must NOT be recreated (that would lose queued events).
        /// </summary>
        public static void Initialize(int? capacity)
        {
            if (!capacity.HasValue || capacity.Value <= 0) return;

            lock (_lock)
            {
                // Channel already created; do not recreate or change capacity.
                if (_channel != null) return;
                _capacity = capacity.Value;
            }
        }

        public static Channel<QueuedPostRequest> Channel
        {
            get
            {
                // Fast path: if already created, no locking needed.
                if (_channel != null) return _channel;

                lock (_lock)
                {
                    if (_channel == null)
                    {
                        // Create the bounded channel exactly once, using:
                        // - configured capacity (if Initialize was called early), otherwise
                        // - default constant capacity.
                        _channel = System.Threading.Channels.Channel.CreateBounded<QueuedPostRequest>(
                            new BoundedChannelOptions(_capacity)
                            {
                                FullMode = BoundedChannelFullMode.DropOldest,
                                SingleReader = false, // Multiple readers (worker tasks)
                                SingleWriter = false  // Multiple writers (concurrent POST calls)
                            });
                    }
                }

                return _channel;
            }
        }
    }

    /// <summary>
    /// Wrapper class for queued POST requests containing the request and callback.
    /// </summary>
    public class QueuedPostRequest
    {
        public RequestModel Request { get; set; }
        public IFlushInterface FlushCallback { get; set; }
        
        /// <summary>
        /// Context data needed for response handling (debug events/logging)
        /// </summary>
        public ResponseDataForDebugging ResponseDataForDebugging { get; set; }
    }

    /// <summary>
    /// Context data needed to handle the response after PostAsync completes.
    /// Contains all the data needed for debug events and logging.
    /// </summary>
    public class ResponseDataForDebugging
    {
        public Dictionary<string, object> Payload { get; set; }
        public string ApiName { get; set; }
        public string ExtraDataForMessage { get; set; }
        public string EventName { get; set; }
        public string UserId { get; set; }
        public string AccountId { get; set; }
    }

    /// <summary>
    /// Background worker that processes POST requests from the channel queue.
    /// Automatically dequeues and processes requests asynchronously.
    /// Uses MAX_CONCURRENT_THREADS worker tasks to limit concurrent processing.
    /// </summary>
    public sealed class PostRequestBackgroundWorker
    {
        private readonly Task[] workerTasks;

        public PostRequestBackgroundWorker()
        {
            // Get max concurrent threads from NetworkManager (configurable via init options)
            int maxThreads = NetworkManager.GetInstance().GetMaxConcurrentThreads();
            
            // Start multiple worker tasks to process requests concurrently
            // Each worker processes one request at a time, limiting concurrency naturally
            workerTasks = new Task[maxThreads];
            for (int i = 0; i < maxThreads; i++)
            {
                workerTasks[i] = Task.Run(ProcessQueueAsync);
            }
        }

        /// <summary>
        /// Waits for all worker tasks to complete processing.
        /// </summary>
        public async Task WaitForCompletionAsync()
        {
            if (workerTasks != null)
            {
                await Task.WhenAll(workerTasks).ConfigureAwait(false);
            }
        }

        private async Task ProcessQueueAsync()
        {
            var reader = PostRequestChannel.Channel.Reader;
            
            // DEQUEUEING LOOP: This continuously reads from the channel
            // WaitToReadAsync waits for items to be available, then TryRead dequeues them
            while (await reader.WaitToReadAsync())
            {
                // DEQUEUEING HAPPENS HERE: TryRead automatically dequeues items from the channel
                while (reader.TryRead(out var queuedRequest))
                {
                    ResponseModel response = null;
                    try
                    {
                        // PostAsync executes synchronously, so we can call it directly
                        var networkManager = NetworkManager.GetInstance();
                        response = networkManager.PostAsync(queuedRequest.Request, queuedRequest.FlushCallback, null, null);
                        
                        // Handle response to extract DaCDN tokens and debug events
                        if (response != null)
                        {
                            HandleResponse(response, queuedRequest.Request, queuedRequest.ResponseDataForDebugging);
                        }

                        // if network call failed, re enqueue the data
                        if (response != null && (response.GetStatusCode() < ConstantsNamespace.Constants.HTTP_SUCCESS_MIN || response.GetStatusCode() >= ConstantsNamespace.Constants.HTTP_SUCCESS_UPPER_BOUND))
                        {
                            bool reEnqueue = PostRequestChannel.Channel.Writer.TryWrite(queuedRequest);
                            if(reEnqueue)
                            {
                                LoggerService.Log(LogLevelEnum.INFO, "RE_ENQUEUE_SUCCESS", null);
                            } 
                        }
                    }
                    catch (Exception ex)
                    {
                        // Log the error for debugging - swallow exception, never throw to user
                        LogManager.GetInstance().ErrorLog("REQUEST_PROCESSING_ERROR", new Dictionary<string, string> 
                        { 
                            { "method", "POST" }, 
                            { "err", ex.Message }
                        });

                        // Notify flush callback of the error
                        queuedRequest.FlushCallback?.OnFlush($"Error occurred while processing request: {ex.Message}", null);
                    }
                }
            }
        }

        /// <summary>
        /// Returns true when the queued POST targets the batch-events endpoint (e.g. holdout impressions with batching disabled).
        /// </summary>
        /// <param name="request">The request being processed by the background worker.</param>
        private static bool IsBatchEventsRequest(RequestModel request)
        {
            // batch-events path is used for multi-event POSTs when SDK batching is off
            var path = request?.GetOptions()?["path"]?.ToString();
            return !string.IsNullOrEmpty(path) &&
                   path.IndexOf("batch-events", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Logs a DEBUG confirmation after a successful batch impression POST (parity with Java BATCH_IMPRESSION_SUCCESS).
        /// </summary>
        /// <param name="request">The batch request whose body contains the "ev" event array.</param>
        private static void LogBatchImpressionSuccess(RequestModel request)
        {
            try
            {
                var body = request.GetBody();
                var eventCount = 0;
                // Count events in the batch payload for the success log message
                if (body != null && body.TryGetValue("ev", out var eventsObj) && eventsObj is System.Collections.IList eventsList)
                {
                    eventCount = eventsList.Count;
                }

                LoggerService.Log(LogLevelEnum.DEBUG, "BATCH_IMPRESSION_SUCCESS", new Dictionary<string, string>
                {
                    { "eventCount", eventCount.ToString() },
                    { "accountId", SettingsManager.GetInstance().AccountId.ToString() }
                });
            }
            catch
            {
                // Swallow logging errors so queue processing is never interrupted
            }
        }

        /// <summary>
        /// Handles the response after PostAsync completes.
        /// Sends debug events on failure and applies panic / force-refresh control from the response body.
        /// </summary>
        /// <param name="response">HTTP response from the POST call.</param>
        /// <param name="request">Original request model (used for UUID in debug events).</param>
        /// <param name="responseDataForDebugging">Payload and metadata for debug event construction.</param>
        private void HandleResponse(ResponseModel response, RequestModel request, ResponseDataForDebugging responseDataForDebugging)
        {
            try
            {
                // Log delivery confirmation for user-facing events (getFlag, track, setAttribute) — parity with Java NETWORK_CALL_SUCCESS
                if (response != null &&
                    responseDataForDebugging != null &&
                    response.GetStatusCode() >= ConstantsNamespace.Constants.HTTP_SUCCESS_MIN &&
                    response.GetStatusCode() <= ConstantsNamespace.Constants.HTTP_SUCCESS_MAX &&
                    !string.IsNullOrEmpty(responseDataForDebugging.ApiName))
                {
                    LoggerService.Log(LogLevelEnum.DEBUG, "NETWORK_CALL_SUCCESS", new Dictionary<string, string>
                    {
                        { "eventName", responseDataForDebugging.EventName ?? request.GetEventName() ?? string.Empty },
                        { "accountId", responseDataForDebugging.AccountId ?? SettingsManager.GetInstance().AccountId.ToString() },
                        { "userId", responseDataForDebugging.UserId ?? string.Empty }
                    });
                }

                // Handle response after PostAsync completes (requires debug context — not set for batch / internal SDK events)
                if (response != null && responseDataForDebugging != null && response.GetTotalAttempts() > 0)
                {
                    var debugEventProps = NetworkUtil.CreateNetworkAndRetryDebugEvent(
                        response,
                        responseDataForDebugging.Payload,
                        responseDataForDebugging.ApiName,
                        responseDataForDebugging.ExtraDataForMessage
                    );
                    debugEventProps["uuid"] = request.GetUuid();
                    DebuggerServiceUtil.SendDebugEventToVWO(debugEventProps);

                    LoggerService.Log(LogLevelEnum.INFO, "NETWORK_CALL_SUCCESS_WITH_RETRIES", new Dictionary<string, string>
                    {
                        { "extraData", $"POST {SettingsManager.GetInstance().hostname + UrlService.GetEndpointWithCollectionPrefix(UrlEnum.EVENTS.GetUrl(), WingifyFmeSdk.Services.SettingsManager.GetInstance().isGatewayServiceProvided)}" },
                        { "attempts", response.GetTotalAttempts().ToString() },
                        { "err", FunctionUtil.GetFormattedErrorMessage(response.GetError() as Exception) }
                    });
                }

                // Log error if status code is not 2xx (regardless of retries)
                if (response != null && (response.GetStatusCode() < ConstantsNamespace.Constants.HTTP_SUCCESS_MIN || response.GetStatusCode() > ConstantsNamespace.Constants.HTTP_SUCCESS_MAX))
                {
                    if (responseDataForDebugging != null)
                    {
                        var responseModel = new ResponseModel();
                        responseModel.SetError(response.GetError() as Exception);
                        responseModel.SetStatusCode(response.GetStatusCode());

                        var debugEventProps = NetworkUtil.CreateNetworkAndRetryDebugEvent(responseModel, responseDataForDebugging.Payload, responseDataForDebugging.ApiName, responseDataForDebugging.ExtraDataForMessage);
                        debugEventProps["uuid"] = request.GetUuid();
                        DebuggerServiceUtil.SendDebugEventToVWO(debugEventProps);
                        LogManager.GetInstance().ErrorLog("NETWORK_CALL_FAILED", new Dictionary<string, string> { { "method", "POST" }, { "err", FunctionUtil.GetFormattedErrorMessage(response?.GetError() as Exception) ?? "No response" } }, new Dictionary<string, object> { { "an", ApiEnum.GET_FLAG.GetValue() } }, false);
                    }
                }

                // Every successful POST may include panicMode / forceRefresh in the response body.
                string rawResponseData = response?.GetData();
                Dictionary<string, object> responseDict = null;
                bool shouldApplyControl = true;
                if (rawResponseData != null)
                {
                    if (rawResponseData.Trim().Length == 0)
                    {
                        // Empty body means disable mode is OFF (same as {}).
                        responseDict = new Dictionary<string, object>();
                    }
                    else
                    {
                        try
                        {
                            var token = Newtonsoft.Json.Linq.JToken.Parse(rawResponseData);
                            if (token.Type == Newtonsoft.Json.Linq.JTokenType.Object)
                                responseDict = token.ToObject<Dictionary<string, object>>();
                            else
                                responseDict = null; // Primitive body ("ok", 1) → treat as no control payload.
                        }
                        catch (Exception)
                        {
                            // Invalid JSON is not a control payload — leave panic unchanged.
                            shouldApplyControl = false;
                        }
                    }
                }
                if (shouldApplyControl && response != null)
                    NetworkUtil.ApplyDaCdnControlFromNetworkResponse(responseDict, response.GetStatusCode());

                // Batch POSTs (and other internal traffic) omit ResponseDataForDebugging — log success here
                if (responseDataForDebugging == null &&
                    response != null &&
                    response.GetStatusCode() >= ConstantsNamespace.Constants.HTTP_SUCCESS_MIN &&
                    response.GetStatusCode() <= ConstantsNamespace.Constants.HTTP_SUCCESS_MAX &&
                    IsBatchEventsRequest(request))
                {
                    LogBatchImpressionSuccess(request);
                }
            }
            catch (Exception ex)
            {
                // Swallow errors in response handling - don't break the queue processing
                LogManager.GetInstance().ErrorLog("RESPONSE_HANDLING_ERROR", new Dictionary<string, string> 
                { 
                    { "err", ex.Message } 
                });
            }
        }
    }
}
