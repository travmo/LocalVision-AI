using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using CodeProject.AI.SDK.API;
using CodeProject.AI.SDK.Backend;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>
    /// Manages the Concurrent Queues
    /// </summary>
    public class QueueServices
    {
        private readonly string[] _doNotLogCommands = { 
            "list-custom", 
            "get_module_status", "status", "get_status", // status is deprecated alias
            "get_command_status"
        };

        private readonly QueueProcessingOptions _settings;
        private readonly ILogger _logger;
        private readonly PerformanceTelemetry? _telemetry;
        private sealed class PendingResponse
        {
            public readonly long Started = Stopwatch.GetTimestamp();
            public readonly TaskCompletionSource<string?> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // Keeping track of the queues being used.  Will be created as needed.
        private readonly ConcurrentDictionary<string, Channel<BackendRequestBase>> _queues =
                            new ConcurrentDictionary<string, Channel<BackendRequestBase>>();
        private readonly ConcurrentDictionary<string, PendingResponse> _pendingResponses =
                            new ConcurrentDictionary<string, PendingResponse>();

        /// <summary>
        /// Creates a new instance of the <see cref="QueueServices" /> object.
        /// </summary>
        /// <param name="options">The queue processing options.</param>
        /// <param name="logger">The logger</param>
        /// <param name="telemetry">Optional performance statistics collector.</param>
        public QueueServices(IOptions<QueueProcessingOptions> options,
                             ILogger<QueueServices> logger, PerformanceTelemetry? telemetry = null)
        {
            _settings = options.Value;
            _logger   = logger;
            _telemetry = telemetry;
        }

        /// <summary>
        /// Checks that a queue exists, and creates it if it doesn't
        /// </summary>
        /// <param name="queueName"></param>
        /// <returns></returns>
        public bool EnsureQueueExists(string queueName)
        {
            return GetOrCreateQueue(queueName) != null;
        }

        /// <summary>
        /// Pushes a request onto a named queue. The request will be handled by a backend process.
        /// </summary>
        /// <param name="queueName">The name of the queue.</param>
        /// <param name="request">The Request to be processed.</param>
        /// <param name="token">The cancellation token</param>
        /// <returns>The response.</returns>
        /// <remarks>We have to be super careful here. We're passing in a BackendRequestBase object
        /// which may be another type, such as BackendRequest. On the other end of this queue we'll
        /// pop this object and pass it to the QueueController, and it will be the original object.
        /// However, if we choose to use a queue mechanism that doesn't maintain the object (eg
        /// converts to JSON) then we may not be able to simply cast this object. It is probably
        /// best to always pass a BackendRequest rather than BackendRequestBase, and accept that
        /// unless we're going to be fancy at the other end, the only things we can rely on are
        /// what's in the BackendRequest object.</remarks>
        public async ValueTask<object> SendRequestAsync(string queueName,
                                                        BackendRequestBase request,
                                                        CancellationToken token = default)
        {
            Channel<BackendRequestBase> queue = GetOrCreateQueue(queueName);

            // The backend process will return a JSON string as a response.
            var pending = new PendingResponse();
            var completion = pending.Completion;

            // Link a completion source to the request ID so that when this request is dequeued we
            // will be able to check that the corresponding task is not completed, but we will also
            // need to be careful to check that pending response actually exists.
            if (!_pendingResponses.TryAdd(request.reqid, pending))
            {
                string msg = $"Unable to add pending response id {request.reqid} to queue '{queueName}'.";
                return new ServerErrorResponse(msg);
            }

            // Setup a request timeout.
            using var cancellationSource = new CancellationTokenSource(_settings.ResponseTimeout);
            var timeoutToken = cancellationSource.Token;

            try
            {
                // Setup the timeout callback.
                using var linkedCTS = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutToken);

                CancellationToken theToken = linkedCTS.Token;
                theToken.Register(() => { completion.TrySetCanceled(); });

                try
                {
                    // Add the request onto the queue (by writing to it). The request will be pulled
                    // from the queue by the backend module's request for a command. The backend
                    // module will send the command result back and this will be used to set the
                    // TaskCompletionResult result.
                    await queue.Writer.WriteAsync(request, theToken).ConfigureAwait(false);
                    if (!_doNotLogCommands.Contains(request.reqtype))
                        _logger.LogTrace($"Client request '{request.reqtype}' in queue '{queueName}' (#reqid {request.reqid})");
                }
                catch (OperationCanceledException)
                {
                    if (timeoutToken.IsCancellationRequested)
                    {
                        RecordQueueOutcome(queueName, request, pending, "admission-timeout");
                        return new ServerErrorResponse($"Request queue '{queueName}' is full (#reqid {request.reqid})");
                    }

                    RecordQueueOutcome(queueName, request, pending, "caller-cancelled");
                    return new ServerErrorResponse($"The request in '{queueName}' was canceled by caller (#reqid {request.reqid})");
                }

                // Await the result of the TaskCompletion for the command that was put on the queue.
                // In other words: wait for the response from the module, and return this response.
                // The module will call the QueueController.SetResponse method via the /queue API,
                // which in turn will call this.SetResponse, which will take the data the module sent
                // and set this data in the TaskCompletionSource object. We get the TaskCompletionSource
                // object from the _pendingResponses dictionary we filled in just a few lines above.
                var jsonString = await completion.Task.ConfigureAwait(false);
                if (jsonString is null)
                    return new ServerErrorResponse($"null json returned from backend (#reqid {request.reqid})");

                if (JsonSerializer.Deserialize<JsonObject>(jsonString) is null)
                    return new ServerErrorResponse($"null object from JSON string (#reqid {request.reqid})");

                return jsonString;
            }
            catch (OperationCanceledException)
            {
                if (timeoutToken.IsCancellationRequested)
                {
                    RecordQueueOutcome(queueName, request, pending, "response-timeout");
                    return new ServerErrorResponse($"The request timed out (#reqid {request.reqid})");
                }

                RecordQueueOutcome(queueName, request, pending, "caller-cancelled");
                return new ServerErrorResponse($"The request was canceled by caller (#reqid {request.reqid})");
            }
            catch (JsonException)
            {
                return new ServerErrorResponse($"Invalid JSON response from backend (#reqid {request.reqid})");
            }
            catch (Exception ex)
            {
                return new ServerErrorResponse(ex.Message + $" (#reqid {request.reqid})");
            }
            finally
            {
                _pendingResponses.TryRemove(request.reqid, out _);
            }
        }

        private void RecordQueueOutcome(string queueName, BackendRequestBase request,
                                        PendingResponse pending, string outcome)
        {
            if (_telemetry is not null && !_doNotLogCommands.Contains(request.reqtype))
                _telemetry.Record("queue:" + queueName.ToLowerInvariant() + ":" + outcome, false,
                    (long)Stopwatch.GetElapsedTime(pending.Started).TotalMilliseconds);
        }

        private Channel<BackendRequestBase> GetOrCreateQueue(string queueName)
        {
            return _queues.GetOrAdd(queueName.ToLower(),
                            Channel.CreateBounded<BackendRequestBase>(_settings.MaxQueueLength));
        }

        /// <summary>
        /// Set the result for the request.
        /// </summary>
        /// <param name="req_id">The Id of the Request.</param>
        /// <param name="responseString">The response value.</param>
        /// <returns></returns>
        public bool SetResult(string req_id, string? responseString)
        {
            // Gets the TaskCompletionSource associated with the command and sets the
            // TaskCompletionSource's result to the response returned from the analysis module,
            // thus completing the client's request.
            if (!_pendingResponses.TryGetValue(req_id, out PendingResponse? pending))
                return false;

            if (!pending.Completion.TrySetResult(responseString))
                return false;

            // Diagnostics must never throw on a malformed module response.
            JsonObject? response;
            try
            {
                response = responseString is null ? null : JsonSerializer.Deserialize<JsonObject>(responseString);
            }
            catch (JsonException)
            {
                return true; // SendRequestAsync reports the invalid JSON.
            }

            if (response is null)
                return true;
            string? command   = response?["command"]?.ToString();
            string? message   = response?["message"]?.ToString();
            string? moduleId  = response?["moduleId"]?.ToString() ?? "(unknown module)";
            string moduleName = response?["moduleName"]?.ToString() ?? "(unknown module)";

            if (!_doNotLogCommands.Contains(command))
            {
                string log = $"Response rec'd from {moduleName}";
                if (command is not null)
                    log += $" command '{command}'";
                log += $" (#reqid {req_id})";

                if (response?["message"] is not null)
                    log += $" ['{message}'] ";

                if (response?["processMs"] is not null)
                    log += $" took {response["processMs"]}ms";

                _logger.LogInformation(log, response?["moduleName"]?? "", LogLevel.Information, "command timing");
            }

            return true;
        }

        /// <summary>
        /// Get a request from the queue.
        /// </summary>
        /// <param name="queueName">The name of the queue.</param>
        /// <returns>A request if available. null if the queue does not exist or empty.</returns>
        public BackendRequestBase? DequeueRequest(string queueName)
        {
            if(!_queues.TryGetValue(queueName.ToLower(), out Channel<BackendRequestBase>? queue))
                return null;

            BackendRequestBase? request;
            do
            {
                if (!queue.Reader.TryRead(out request))
                    return null;

            } while (!ValidateRequest(request, queueName));

            return request;
        }

        /// <summary>
        /// Get a request from the queue.
        /// </summary>
        /// <param name="queueName">The name of the queue.</param>
        /// <param name="token">The cancellation token</param>
        /// <returns>A request if available. null if the queue does not exist or is cancelled 
        /// waiting for a value.</returns>
        public async ValueTask<BackendRequestBase?> DequeueRequestAsync(string queueName, 
                                                                        CancellationToken token = default)
        {
            if (!_queues.TryGetValue(queueName.ToLower(), out Channel<BackendRequestBase>? queue))
                return null;

            BackendRequestBase? request = null;
            do
            {
                // setup a request timeout.
                using var cancellationSource            = new CancellationTokenSource(_settings.CommandDequeueTimeout);
                var timeoutToken                        = cancellationSource.Token;
                using var linkedCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutToken);
                var theToken                            = linkedCancellationTokenSource.Token;

                // NOTE FOR VS CODE users: In debug, you may want to uncheck "All Exceptions" under the
                // breakpoints section (the bottom section) of the Run and Debug tab.

                if (token.IsCancellationRequested || timeoutToken.IsCancellationRequested)
                    return null;

                try
                {
                    request = await queue.Reader.ReadAsync(theToken).ConfigureAwait(false);
                    if (request != null && !_doNotLogCommands.Contains(request.reqtype))
                        _logger.LogTrace($"Request '{request.reqtype}' dequeued from '{queueName}' (#reqid {request.reqid})");
                }
                catch (OperationCanceledException)
                {
                }
                catch(Exception e)
                {
                    Console.WriteLine("Error DequeueRequestAsync: " + e.Message);
                    return null;
                }
            }
            while (request == null || !ValidateRequest(request, queueName));  

            return request;
        }

        private bool ValidateRequest(BackendRequestBase request, string queueName)
        {
            if (!_pendingResponses.TryGetValue(request.reqid, out var pending)
                || pending.Completion.Task.IsCompleted)
                return false;

            // This is server-side dispatch wait, including channel admission delay.
            // It does not include any additional queue inside the inference module.
            if (_telemetry is not null && !_doNotLogCommands.Contains(request.reqtype))
                _telemetry.Record("queue:" + queueName.ToLowerInvariant(), true,
                    (long)Stopwatch.GetElapsedTime(pending.Started).TotalMilliseconds);
            return true;
        }
    }
}
