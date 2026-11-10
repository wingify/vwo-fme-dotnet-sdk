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
using System.Collections.Concurrent;
using System.Threading;
using WingifyFmeSdk.Utils;
using WingifyFmeSdk.Packages.Logger.Enums;
using WingifyFmeSdk.Packages.Logger.Core;
using WingifyFmeSdk.Constants;
using ConstantsNamespace = WingifyFmeSdk.Constants;
using WingifyFmeSdk.Interfaces.Batching;
using WingifyFmeSdk.Enums;

namespace WingifyFmeSdk.Services
{
    public class BatchEventQueue
    {
        internal ConcurrentQueue<Dictionary<string, object>> batchQueue = new ConcurrentQueue<Dictionary<string, object>>();
        internal int eventsPerRequest = ConstantsNamespace.Constants.DEFAULT_EVENTS_PER_REQUEST ;
        internal int requestTimeInterval = ConstantsNamespace.Constants.DEFAULT_REQUEST_TIME_INTERVAL;
        internal Timer timer;
        private readonly object _lock = new object();
        private readonly int accountId;
        private readonly string sdkKey;
        private IFlushInterface flushCallback;
        private readonly PanicModeForcedRefreshControlService panicControl;

        public BatchEventQueue(
            int eventsPerRequest,
            int requestTimeInterval,
            int accountId,
            string sdkKey,
            IFlushInterface flushCallback = null,
            PanicModeForcedRefreshControlService panicControl = null)
        {
            this.eventsPerRequest = eventsPerRequest;
            this.requestTimeInterval = requestTimeInterval;
            this.accountId = accountId;
            this.sdkKey = sdkKey;
            this.flushCallback = flushCallback;
            this.panicControl = panicControl;

            LoggerService.Log(LogLevelEnum.DEBUG, "BatchEventQueue initialized with eventsPerRequest: " + eventsPerRequest + " and requestTimeInterval: " + requestTimeInterval);
        }

        /// <summary>
        /// Enqueues an event to the batch queue.
        /// Events are dropped (not queued) while disable mode is active.
        /// </summary>
        /// <param name="eventData">The event data to enqueue.</param>
        public void Enqueue(Dictionary<string, object> eventData)
        {
            // Do not queue events while disable mode is active.
            if (panicControl != null && panicControl.IsPanicModeActivated())
            {
                // Walk nested payload shape to log the blocked event name when available.
                string eventName = "event";
                if (eventData != null &&
                    eventData.TryGetValue("d", out var dObj) &&
                    dObj is Dictionary<string, object> dDict &&
                    dDict.TryGetValue("event", out var eventObj) &&
                    eventObj is Dictionary<string, object> eventDict &&
                    eventDict.TryGetValue("props", out var propsObj) &&
                    propsObj is Dictionary<string, object> propsDict &&
                    propsDict.TryGetValue("name", out var nameObj) &&
                    nameObj != null)
                {
                    eventName = nameObj.ToString();
                }

                LoggerService.Log(LogLevelEnum.INFO, "API_BLOCKED_BY_PANIC_MODE",
                    new Dictionary<string, string> { { "apiName", eventName } });
                return;
            }

            batchQueue.Enqueue(eventData);
            LoggerService.Log(LogLevelEnum.DEBUG, $"Event added to queue. Current queue size: {batchQueue.Count}");

            // Lazily create the timer when the first event is enqueued
            // Check outside the lock first to avoid unnecessary contention
            if(timer == null && !batchQueue.IsEmpty)
            {
                lock (_lock)
                {
                    // Check again inside the lock to handle the race condition
                    // where multiple threads might have passed the first check
                    if (timer == null && !batchQueue.IsEmpty)
                    {
                        CreateNewBatchTimer();
                    }
                }
            }

            // If batch size reaches the limit, trigger flush
            if (batchQueue.Count >= eventsPerRequest)
            {
                LoggerService.Log(LogLevelEnum.DEBUG, "Queue reached max capacity, flushing now...");
                Flush();
            }
        }

        /// <summary>
        /// Creates a new timer for batch flushing.
        /// </summary>
        private void CreateNewBatchTimer()
        {
            timer = new Timer(_ => Flush(), null, requestTimeInterval * 1000, requestTimeInterval * 1000);
        }

        /// <summary>
        /// Flushes the batch queue by sending all events to the server.
        /// During disable mode, queued events are discarded and no network call is made.
        /// </summary>
        /// <param name="isManualFlush">When <c>true</c>, logs queue size before flushing.</param>
        /// <returns>void</returns>
        public void Flush(bool isManualFlush = false)
        {
            // Drop queued events and skip network send during disable mode.
            if (panicControl != null && panicControl.IsPanicModeActivated())
            {
                DiscardAndLogQueuedEventsDueToPanic();
                return;
            }

            lock (_lock)
            {
                if (isManualFlush)
                {
                    if (!batchQueue.IsEmpty)
                    {
                        int queueSize = batchQueue.Count;
                        LoggerService.Log(LogLevelEnum.DEBUG, $"Manual flush initiated with queue size: {queueSize}");

                        // In manual flush, flush all the events present in the queue at this moment in a single batch
                        var eventsToSend = DequeueBatch(queueSize);

                        // Panic can latch after drain (TTS-3132). Do not send events already dequeued.
                        if (ShouldSkipSendBecausePanicLatchedMidFlush())
                            return;

                        LoggerService.Log(LogLevelEnum.INFO, $"Flushing {eventsToSend.Count} events manually.");

                        SendBatchEvents(eventsToSend);
                           
                        // Stop the timer only if the queue is empty after manual flush
                        if (batchQueue.IsEmpty)
                        {
                            StopTimer();
                        }

                    }
                    else
                    {
                        // If the queue is empty during a manual flush
                        LoggerService.Log(LogLevelEnum.DEBUG, "Queue is empty. No events to flush.");
                        // Stop the timer if there are no events
                        StopTimer();
                    }
                }
                else
                {   
                    //flush at most eventsPerRequest events in a single batch
                    List<Dictionary<string, object>> eventsToSend = DequeueBatch(eventsPerRequest);

                    // Panic can latch after drain (TTS-3132). Do not send events already dequeued.
                    if (ShouldSkipSendBecausePanicLatchedMidFlush())
                        return;

                    SendBatchEvents(eventsToSend);
            
                    // Stop the timer only if the queue is empty after this automatic flush
                    if (batchQueue.IsEmpty)
                    {
                        StopTimer();
                    }

                }
            }
        }

        /// <summary>
        /// Removes every queued event without sending them and stops the batch timer (TTS-3132).
        /// </summary>
        /// <returns>Number of events discarded.</returns>
        public int DiscardQueuedEvents()
        {
            int discardedCount = 0;
            while (batchQueue.TryDequeue(out _))
            {
                discardedCount++;
            }
            // Cancel the flush timer so a later tick cannot send events queued before panic.
            StopTimer(force: true);
            return discardedCount;
        }

        /// <summary>
        /// Logs that flush is blocked and discards remaining queued events without sending them.
        /// </summary>
        /// <returns>void</returns>
        private void DiscardAndLogQueuedEventsDueToPanic()
        {
            // Same logs as Node BatchEventsQueue.flush when panic is already on.
            LoggerService.Log(LogLevelEnum.INFO, "API_BLOCKED_BY_PANIC_MODE",
                new Dictionary<string, string> { { "apiName", "flushEvents" } });
            int discardedCount = DiscardQueuedEvents();
            if (discardedCount > 0)
            {
                LoggerService.Log(LogLevelEnum.INFO, "EVENTS_DISCARDED_DUE_TO_PANIC_MODE",
                    new Dictionary<string, string> { { "count", discardedCount.ToString() } });
            }
        }

        /// <summary>
        /// Returns whether panic latched after this flush already drained events, so the send must be skipped.
        /// Remaining queued events are discarded; drained events are dropped and not re-queued (TTS-3132).
        /// </summary>
        /// <returns><c>true</c> when the caller must return without sending the drained batch.</returns>
        private bool ShouldSkipSendBecausePanicLatchedMidFlush()
        {
            // Recheck after DequeueBatch so a concurrent off→on latch cannot still POST drained events.
            if (panicControl == null || !panicControl.IsPanicModeActivated())
                return false;
            DiscardAndLogQueuedEventsDueToPanic();
            return true;
        }

        /// <summary>
        /// Flushes the queue and clears the timer
        /// </summary>
        public void FlushAndClearTimer()
        {
            // First, flush the events manually
            Flush(true);
            // Explicitly clear the timer irrespective of queue state (used during shutdown)
            StopTimer(force: true);
        }

        /// <summary>
        /// Dequeues a batch of events from the queue.
        /// </summary>
        /// <param name="maxBatchSize">The maximum number of events to dequeue </param>
        /// <returns>A list of events to dequeue.</returns>
        private List<Dictionary<string, object>> DequeueBatch(int maxBatchSize)
        {
            var eventsToSend = new List<Dictionary<string, object>>(maxBatchSize);

            // Dequeue up to maxBatchSize events from the queue
            for (int i = 0; i < maxBatchSize; i++)
            {
                if (batchQueue.TryDequeue(out var eventItem))
                {
                    eventsToSend.Add(eventItem);
                }
                else
                {
                    break;
                }
            }

            return eventsToSend;
        }

        /// <summary>
        /// Stops the timer if it is running.
        /// </summary>
        /// <param name="force">If true, stops the timer even if the queue is not empty.</param>
        private void StopTimer(bool force = false)
        {
            lock (_lock)
            {
                if (timer != null)
                {
                    if (force || batchQueue.IsEmpty)
                    {
                        timer.Dispose();
                        timer = null;
                    }
                }
            }
        }

        /// <summary>
        /// Sends a batch of events to the server.
        /// </summary>
        /// <param name="events">The batch of events to send.</param>
        private void SendBatchEvents(List<Dictionary<string, object>> events)
        {
            try
            {
                NetworkUtil.SendPostBatchRequest(events, accountId, sdkKey, flushCallback);
            }
            catch (Exception ex)
            {
                LoggerService.Log(LogLevelEnum.ERROR, "BATCH_FLUSH_FAILED", new Dictionary<string, string> { { "err", ex.Message } });
            }
        }
    }
}