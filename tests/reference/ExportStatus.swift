import Foundation

// Every combination the iOS status rules distinguish, plus fictional monitoring texts.
private func null(_ value: Any?) -> Any { value ?? NSNull() }
private func json(_ value: StatusPresentation) -> [String: Any] {
    ["title": value.title, "tone": String(describing: value.tone), "detail": null(value.detail), "state": null(value.updateState.map { String(describing: $0) })]
}

func exportStatusCases() -> [String: Any] {
    let states: [DataUpdateState] = [.unused, .unconfirmed, .checking, .confirmed, .updateAvailable, .updateWaiting, .failed, .unavailable]
    let names = ["架空データA", "架空データB", "架空データC"]
    var summaries: [[String: Any]] = []
    for first in states { for second in states { for third in [DataUpdateState.unused, .checking, .unavailable] {
        let values = zip(names, [first, second, third]).map { (title: $0, state: $1) }
        summaries.append(["states": values.map { String(describing: $0.state) }, "summary": json(.dataSummary(values))])
    } } }

    let date = Date(timeIntervalSince1970: 1_964_000_000)
    let installed = DistributedRevisionConfirmation.Installation(revision: String(repeating: "A", count: 43), acquiredAt: date)
    let results: [(String, DistributedRevisionConfirmation?)] = [("none", nil), ("unchanged", .init(installation: installed, result: .unchanged, at: date)),
        ("adopted", .init(adopted: installed, at: date)), ("failed", .init(failed: installed, previous: nil, at: date))]
    var downloads: [[String: Any]] = []
    for acquired in [false, true] { for available in [false, true] { for failed in [false, true] { for busy in [false, true] { for (name, confirmation) in results {
        downloads.append(["acquired": acquired, "available": available, "failed": failed, "busy": busy, "confirmation": name,
            "state": String(describing: DataUpdateState.distributed(acquired: acquired, updateAvailable: available, failed: failed, busy: busy, confirmation: confirmation)),
            "status": json(.downloaded(acquired: acquired, updateAvailable: available, failed: failed, busy: busy, confirmation: confirmation))])
    } } } } }

    var events: [[String: Any]] = []
    let evidences: [(String, SchoolEventsSourcePresentation.Evidence)] = [("Unknown", .unknown), ("Checking", .checking), ("Matched", .matched), ("Differs", .differs)]
    for flags in 0..<32 { for (name, evidence) in evidences { for extra in 0..<4 {
        let source = SchoolEventsSourcePresentation(message: "架空の確認結果", warningMessage: extra & 1 == 1 ? "架空の警告" : nil, lastSuccessfulMessage: nil,
            lastSuccessAt: nil, receivedAt: nil, evidence: evidence, updateWaiting: extra & 2 == 2)
        let value = StatusPresentation.schoolEvents(ready: flags & 1 == 0, failed: flags & 2 != 0, checking: flags & 4 != 0,
            cacheFailed: flags & 8 != 0, acquired: flags & 16 != 0, source: extra == 0 && name == "Unknown" ? nil : source)
        events.append(["flags": flags, "evidence": name, "extra": extra, "status": json(value)])
    } } }

    let monitors = ["operational", "degraded", "downtime", "maintenance", "not_monitored", "recovered", "recovered_degraded", "unknown"].map { name -> [String: Any] in
        let state = ServiceStatusSnapshot.State(rawValue: name)!
        return ["state": name, "current": json(state.presentation), "history": json(ServiceStatusSnapshot.historyPresentation(state))]
    }
    let texts = ["架空API is down", " is down", "架空API went down.", "架空API recovered.", "架空API recovered", "架空の作業\n架空API is down", "  架空API is down \n", "架空の障害を調査しています。"]
        .map { ["text": $0, "shown": ServiceStatusSnapshot.incidentText($0)] }
    let durations = [0.0, 0.4, 0.5, 1, 59.5, 60, 61, 3_600, 3_661, 4_307, 86_399, 86_400, 90_061, 172_800, -5]
        .map { value -> [String: Any] in ["seconds": value, "shown": JapaneseDateDisplay.duration(value, in: Locale(identifier: "ja_JP"))] }
    let network: [[String: Any]] = [("Unknown", nil), ("Satisfied", .satisfied), ("Unsatisfied", .unsatisfied), ("RequiresConnection", .requiresConnection)]
        .map { (name: String, path: NetworkPathState?) in ["path": name, "status": json(.network(path))] }
    return ["summaries": summaries, "downloads": downloads, "events": events, "monitors": monitors, "texts": texts,
            "durations": durations, "network": network, "files": exportFileChecks()]
}

/// Every pair and a set of four files, each ending in one of the outcomes a check can report.
private func exportFileChecks() -> [[String: Any]] {
    let start = Date(timeIntervalSince1970: 1_964_000_000)
    let ends = ["Unchanged", "Reanalyzed", "Updated", "Failed", "Cancelled", "Replaced", "Acquiring", "CheckingDigest", "Parsing", "Saving", "WaitingForPrevious", "Pending"]
    func run(_ sources: [FileCheckRun.Source], _ names: [String]) -> [String: Any] {
        var value = FileCheckRun(sources: sources, deferred: Set(zip(sources, names).filter { $1 == "WaitingForPrevious" }.map(\.0)), startedAt: start)
        var statuses: [FileCheckRun.Source: FilePipeline.Status] = [:]
        for (source, name) in zip(sources, names) where name != "Pending" && name != "WaitingForPrevious" {
            let stage: FilePipeline.Stage = switch name {
            case "Unchanged": .unchanged
            case "Reanalyzed", "Updated", "Replaced": .succeeded
            case "Failed": .failed
            case "Cancelled": .cancelled
            case "Acquiring": .acquiring
            case "CheckingDigest": .checkingDigest
            case "Parsing": .parsing
            default: .saving
            }
            var status = FilePipeline.Status(id: UUID(), requestID: UUID(), reason: name == "Replaced" ? .selection : .manual, stage: stage,
                waitingForWorker: false, attempt: 0, startedAt: start.addingTimeInterval(1))
            status.sameContent = name == "Reanalyzed"
            if ["Unchanged", "Reanalyzed", "Updated", "Failed", "Cancelled", "Replaced"].contains(name) { status.requestFinishedAt = start.addingTimeInterval(2) }
            statuses[source] = status
        }
        value.adopt(operations: statuses.mapValues { (id: $0.requestID, startedAt: $0.startedAt) })
        value.update(statuses: statuses)
        return ["kinds": sources.map(\.rawValue), "ends": names, "finished": value.isFinished, "progress": value.progressTitle,
                "detail": null(value.progressDetail), "result": null(value.resultMessage), "tone": String(describing: value.resultTone)]
    }
    var cases = [run([], [])]
    for first in ends { for second in ends { cases.append(run([.timetable, .changes], [first, second])) } }
    for offset in ends.indices { cases.append(run([.timetable, .changes, .exam, .examReturn], (0..<4).map { ends[(offset + $0 * 5) % 6] })) }
    return cases
}
