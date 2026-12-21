import Foundation
import Synchronization
import Testing
@testable import UncloudKit

@Suite struct StoppableTests {
    private final class Seen: Sendable {
        let started = Mutex(0), stopped = Mutex(0)
        let done = Mutex<(@Sendable (Result<Int, any Error>) -> Void)?>(nil)
    }

    private struct Trouble: Error {}

    /// Waits for something that's never answered unless `seen.done` is called.
    private func begin(_ seen: Seen) -> Task<Int, any Error> {
        Task {
            try await stoppable { done in
                seen.done.withLock { $0 = done }
                seen.started.withLock { $0 += 1 }
                return { seen.stopped.withLock { $0 += 1 } }
            }
        }
    }

    private func untilStarted(_ seen: Seen) async throws {
        while seen.started.withLock({ $0 }) == 0 { try await Task.sleep(for: .milliseconds(1)) }
    }

    @Test func theAnswerIsWaitedForAndNothingIsCalledOff() async throws {
        let seen = Seen()
        let task = begin(seen)
        try await untilStarted(seen)
        seen.done.withLock { $0 }?(.success(7))
        #expect(try await task.value == 7)
        // Said again, it's not heard.
        seen.done.withLock { $0 }?(.failure(Trouble()))
        #expect(seen.stopped.withLock { $0 } == 0)
    }

    @Test func cancelledItIsCalledOffAtOnceThoughNothingEverAnswers() async throws {
        let seen = Seen()
        let task = begin(seen)
        try await untilStarted(seen)
        task.cancel()
        await #expect(throws: CancellationError.self) { try await task.value }
        #expect(seen.stopped.withLock { $0 } == 1)
        seen.done.withLock { $0 }?(.success(7))
    }

    @Test func cancelledBeforehandItIsNeverBegun() async throws {
        let seen = Seen()
        let task = Task {
            withUnsafeCurrentTask { $0?.cancel() }
            return try await begin(seen, inline: true)
        }
        await #expect(throws: CancellationError.self) { try await task.value }
        #expect(seen.started.withLock { $0 } == 0)
    }

    private func begin(_ seen: Seen, inline: Bool) async throws -> Int {
        try await stoppable { _ in
            seen.started.withLock { $0 += 1 }
            return {}
        }
    }

    @Test func whatFailsAtOnceIsCalledOffToo() async throws {
        let seen = Seen()
        await #expect(throws: Trouble.self) {
            let _: Int = try await stoppable { done in
                done(.failure(Trouble()))
                return { seen.stopped.withLock { $0 += 1 } }
            }
        }
        #expect(seen.stopped.withLock { $0 } == 1)
    }
}
