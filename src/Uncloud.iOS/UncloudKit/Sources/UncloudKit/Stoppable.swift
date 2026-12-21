import Synchronization

/// Waits for the answer to something that's begun with a callback and can be called off, such as PhotoKit's requests, and
/// calls it off when the task that's waiting is cancelled. Whoever waits hears at once, whatever the callback does after.
///
/// - Parameter start: Begins it, to say what comes of it once, and returns how to call it off. Not called for a task that's
///   been cancelled already.
public func stoppable<Value: Sendable>(
    _ start: (_ done: @escaping @Sendable (Result<Value, any Error>) -> Void) -> @Sendable () -> Void
) async throws -> Value {
    let waiting = Waiting<Value>()
    return try await withTaskCancellationHandler {
        try await withCheckedThrowingContinuation { continuation in
            guard waiting.begin(continuation) else { return }
            waiting.started(start { waiting.end($0) })
        }
    } onCancel: {
        waiting.end(.failure(CancellationError()))
    }
}

private final class Waiting<Value: Sendable>: Sendable {
    private struct State {
        var continuation: CheckedContinuation<Value, any Error>?
        var stop: (@Sendable () -> Void)?
        /// What came of it, the first that was said.
        var result: Result<Value, any Error>?
    }

    private let state = Mutex(State())

    /// - Returns: Whether it's still wanted.
    func begin(_ continuation: CheckedContinuation<Value, any Error>) -> Bool {
        let over = state.withLock { state in
            if state.result == nil { state.continuation = continuation }
            return state.result
        }
        guard let over else { return true }
        continuation.resume(with: over)
        return false
    }

    func started(_ stop: @escaping @Sendable () -> Void) {
        // Over before it could be said how to call it off.
        let failed = state.withLock { state in
            if state.result == nil { state.stop = stop }
            if case .failure = state.result { return true }
            return false
        }
        if failed { stop() }
    }

    func end(_ result: Result<Value, any Error>) {
        let (continuation, stop) = state.withLock { state -> (CheckedContinuation<Value, any Error>?, (@Sendable () -> Void)?) in
            guard state.result == nil else { return (nil, nil) }
            state.result = result
            defer { (state.continuation, state.stop) = (nil, nil) }
            return (state.continuation, state.stop)
        }
        if case .failure = result { stop?() }
        continuation?.resume(with: result)
    }
}
