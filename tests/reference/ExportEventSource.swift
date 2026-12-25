import Foundation

// Pseudo-random but fixed combinations of what the School Events checks can answer. All values are fictional.
private struct Picker {
    var state: UInt64
    mutating func pick<T>(_ values: [T]) -> T {
        state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
        return values[Int((state >> 33) % UInt64(values.count))]
    }
}
private let now = Date(timeIntervalSince1970: 1_964_000_000)
private func null(_ value: Any?) -> Any { value ?? NSNull() }
private func text(_ ago: Double?) -> String? { ago.map { ISO8601DateFormatter().string(from: now.addingTimeInterval(-$0)) } }
private func seconds(_ date: Date?) -> Any { null(date.map { Int($0.timeIntervalSince1970) }) }
private func version(_ character: Character) -> String { "sha256-" + String(repeating: character, count: 64) }
private func object<T: Encodable>(_ value: T) -> Any { try! JSONSerialization.jsonObject(with: JSONEncoder().encode(value)) }
private func json(_ value: SchoolEventsSourcePresentation) -> [String: Any] {
    ["message": value.message, "warning": null(value.warningMessage), "lastMessage": null(value.lastSuccessfulMessage), "lastAt": seconds(value.lastSuccessAt),
     "evidence": String(describing: value.evidence), "waiting": value.updateWaiting, "official": null(value.officialSourceURL?.absoluteString),
     "ended": value.comparisonEnded]
}

func exportEventSourceCases() throws -> [String: Any] {
    let hour = 3_600.0, failure = "元PDFの更新状況を確認できませんでした。"
    var picker = Picker(state: 20_320_401)
    func response(_ year: Int, _ data: String) throws -> SchoolEventsSourceStatus {
        let status = picker.pick(["matched", "matched", "source_differs", "source_differs", "unavailable", "unknown"])
        let ages: [Double?] = [0, hour, 24 * hour - 1, 24 * hour, 48 * hour - 1, 48 * hour, -hour]
        let age = status == "matched" || status == "source_differs" ? picker.pick(ages) : picker.pick(ages + [nil])
        let success = age == nil ? nil : status == "matched" || status == "source_differs" ? status : picker.pick(["matched", "source_differs"])
        var body: [String: Any] = ["version": "v1", "schoolYear": year, "dataVersion": data, "adoptedSourcePdfSha256": String(repeating: "a", count: 64), "status": status,
            "lastSuccessfulStatus": null(success), "lastSuccessAt": null(text(age)), "lastAttemptAt": NSNull(), "nextAttemptAt": NSNull(),
            "checking": picker.pick([true, false, false, false, false]), "stale": picker.pick([true, false, false, false, false])]
        // A missing address and null mean different things.
        let link: Any? = picker.pick([nil, nil, NSNull(), "https://www.kagawa-nct.ac.jp/fictional/\(year).pdf", "https://example.invalid/a.pdf"])
        if let link { body["sourceUrl"] = link }
        return try SchoolEventsSourceStatus.decode(JSONSerialization.data(withJSONObject: body), year: year)
    }
    var device: [[String: Any]] = []
    for _ in 0..<600 {
        let year = picker.pick([2026, 2032])
        let payload = try JSONDecoder().decode(SchoolEventsPayload.self, from: JSONSerialization.data(withJSONObject: ["version": "v1", "schoolYear": year,
            "sourcePdfSha256": String(repeating: "a", count: 64), "sourcePdfETag": NSNull(), "events": [[String: String]]()] as [String: Any]))
        let saved = SavedSchoolEvents(fetchedAt: now, payload: payload, apiETag: nil, responseDataVersion: version("b"))
        var cached: SavedSchoolEventsSourceStatus?
        if picker.pick([true, true, true, true, true, false]) {
            let data = version(picker.pick(["b", "b", "b", "b", "c"]))
            let previous = picker.pick([true, false]) ? SavedSchoolEventsSourceStatus(receivedAt: now, response: try response(year, data)) : nil
            cached = .init(receivedAt: now.addingTimeInterval(-picker.pick([0, 1, 59, 60, 12 * hour - 1, 12 * hour, -5])), response: try response(year, data), previous: previous)
        }
        let failed = picker.pick([true, false, false, false]), checking = picker.pick([true, false, false, false, false])
        let first: Double? = failed ? picker.pick([0, 48 * hour - 1, 48 * hour]) : nil
        let result = SchoolEventsSourcePresentation.make(saved: saved, cached: cached, error: failed ? failure : nil, now: now,
            firstFailureAt: first.map { now.addingTimeInterval(-$0) }, checking: checking)
        device.append(["year": year, "received": seconds(cached?.receivedAt), "response": null(cached.map { object($0.response) }),
            "previous": null(cached?.previousSuccess.map(object)), "failed": failed, "first": seconds(first.map { now.addingTimeInterval(-$0) }), "checking": checking, "expected": json(result)])
    }

    var publisher: [[String: Any]] = []
    for _ in 0..<80 {
        var status = EventPublisherStatus()
        var steps: [[String: Any]] = []
        for step in 0..<6 {
            let at = now.addingTimeInterval(Double(step) * 60)
            let versions = (0..<picker.pick([0, 1, 1, 2])).map { _ -> [String: Any] in
                let source = picker.pick(["matched", "matched", "source_differs", "unknown"]), review = picker.pick(["reviewed", "reviewed", "unknown"])
                return ["schoolYear": picker.pick([2026, 2026, 2032]), "format": picker.pick(["v2", "v2", "v2", "v1", "v3"]), "dataVersion": picker.pick([version("b"), version("c"), "invalid"]),
                    "sourceState": source, "sourceCheckedAt": null(source == "unknown" ? nil : text(picker.pick([0, 60, 120, 600, -900]))),
                    "reviewState": review, "reviewCheckedAt": null(review == "unknown" ? nil : text(picker.pick([0, 60, -900])))]
            }
            let checked = picker.pick([0.0, 60, 60, 3_600]), valid = picker.pick([180.0, 180, 1])
            let body: [String: Any] = ["schemaVersion": 1, "service": "takupoke-api", "checkedAt": text(checked - Double(step) * 60)!, "validUntil": text(-9_000)!, "features": [Any](),
                "data": ["events": ["checkedAt": text(checked - Double(step) * 60)!, "validUntil": text(checked - Double(step) * 60 - valid - checked)!, "versions": versions] as [String: Any]]]
            let snapshot = try FunctionalStatusSnapshot.decode(JSONSerialization.data(withJSONObject: body), service: .api)
            status.accept(snapshot, at: at)
            let difference: Double? = picker.pick([nil, nil, 30, 300])
            let link: SchoolEventsSourceStatus.SourceLink = picker.pick([.unspecified, .unspecified, .ended, .address("https://www.kagawa-nct.ac.jp/fictional/a.pdf")])
            var previous: SchoolEventsSourcePresentation? = difference.map { .init(message: "架空の差異", warningMessage: "架空の差異", lastSuccessfulMessage: nil,
                lastSuccessAt: now.addingTimeInterval(-$0), receivedAt: nil, evidence: .differs, updateWaiting: true) }
                ?? picker.pick([nil, .init(message: "架空の結果", warningMessage: nil, lastSuccessfulMessage: nil, lastSuccessAt: now.addingTimeInterval(-90), receivedAt: nil, evidence: .unknown)])
            previous?.sourceLink = link
            let shown = [2026, 2032].map { year in
                null(status.presentation(year: year, format: "v2", online: snapshot.eventVersion(year: year, format: "v2", at: at), previous: previous, at: at).map(json))
            }
            let restored = EventPublisherStatus(archive: status.archive)
            steps.append(["at": seconds(at), "status": body, "device": null(difference == nil ? (previous == nil ? nil : "result") : "difference"), "deviceAt": seconds(previous?.lastSuccessAt), "link": String(describing: link),
                "shown": shown, "recorded": [2026, 2032].map { null(status.observation(year: $0, format: "v2")?.version.dataVersion) },
                "restored": [2026, 2032].map { null(restored.observation(year: $0, format: "v2")?.version.dataVersion) }])
        }
        publisher.append(["steps": steps])
    }
    var instructions: [[String: Any]] = []
    let titles = ["月曜日授業", " 金曜日授業 ", "架空振替日"], tags = ["曜日振替", "曜日振替", "行事"]
    let values: [Any?] = [nil, NSNull(), [String: Any](), "weekday", ["type": "future"], ["type": "future", "weekday": 1], ["type": "weekday"]] +
        (0...6).map { ["type": "weekday", "weekday": $0] as [String: Any] } + [["type": "weekday", "weekday": "1"]]
    for title in titles { for tag in Set(tags).sorted() { for value in values { for format in ["v1", "v2"] {
        var event: [String: Any] = ["title": title, "tag": tag]
        if format == "v2" { event["eventId"] = "fictional-1"; event["ranges"] = [["startDate": "2032-10-04", "endDate": "2032-10-04"], ["startDate": "2032-11-01", "endDate": "2032-11-02"]] }
        else { event["startDate"] = "2032-10-04"; event["endDate"] = "2032-10-04" }
        if let value { event["timetable"] = value }
        let body: [String: Any] = ["version": format, "schoolYear": 2032, "sourcePdfSha256": String(repeating: "a", count: 64), "events": [event]]
        let payload = try? SchoolEventsPayload.decode(JSONSerialization.data(withJSONObject: body), requestedYear: 2032)
        instructions.append(["body": body, "weekdays": null(payload.map { $0.projectedEvents.map { null($0.classification?.scheduleDay) } })])
    } } } }
    return ["device": device, "publisher": publisher, "instructions": instructions]
}
