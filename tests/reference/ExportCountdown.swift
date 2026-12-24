import Foundation

// Fictional events and items evaluated by the iOS countdown rules.
private func day(_ text: String) -> SchoolDate { SchoolDate(iso8601: text)! }
private func null(_ value: Any?) -> Any { value ?? NSNull() }
private func json(_ dates: CountdownDates) -> [String: Any] {
    ["title": dates.title, "ranges": dates.ranges.map { [$0.start.iso8601, $0.end.iso8601] }]
}
private func dates(_ title: String, _ ranges: [[String]]) -> CountdownDates {
    CountdownDates(title: title, ranges: ranges.map { CountdownRange(start: day($0[0]), end: day($0[$0.count - 1])) })
}
private func stage(_ phase: CountdownPhase) -> [String: Any] {
    switch phase {
    case .upcoming(let days): return ["stage": "Upcoming", "days": days, "active": phase.active]
    case .today: return ["stage": "Today", "days": 0, "active": phase.active]
    case .firstDay: return ["stage": "FirstDay", "days": 0, "active": phase.active]
    case .inProgress: return ["stage": "InProgress", "days": 0, "active": phase.active]
    case .lastDay: return ["stage": "LastDay", "days": 0, "active": phase.active]
    case .finished: return ["stage": "Finished", "days": 0, "active": phase.active]
    }
}
private func fraction(_ progress: CountdownProgress) -> Any {
    switch progress {
    case .hidden: return "Hidden"
    case .invalid: return "Invalid"
    case .value(let value): return value
    }
}
private func event(_ year: Int, _ id: String, _ title: String, _ tag: String, _ ranges: [[String]]) -> CountdownPublicEvent {
    CountdownPublicEvent(reference: .init(year: year, eventID: id), dates: dates(title, ranges), tag: tag)
}
private func json(_ event: CountdownPublicEvent) -> [String: Any] {
    ["year": event.reference.year, "id": event.reference.eventID, "tag": event.tag, "dates": json(event.dates)]
}

func exportCountdownCases() -> [String: Any] {
    let spans = [dates("架空一日行事", [["2028-02-29"]]), dates("架空期間行事", [["2027-12-30", "2028-01-03"]]),
                 dates("架空分割行事", [["2032-06-07", "2032-06-08"], ["2032-06-10", "2032-06-11"]])]
    var phases: [[String: Any]] = []
    for item in spans {
        for offset in [-400, -31, -30, -15, -14, -8, -7, -1, 0, 1, 2, 3, 4, 5, 30] {
            let today = item.start.addingDays(offset)!
            let phase = item.phase(on: today)
            phases.append(["dates": json(item), "day": today.iso8601, "phase": stage(phase),
                "lookahead": CountdownLookahead.allCases.sorted { $0.rawValue < $1.rawValue }.map { $0.includes(phase) },
                "progress": [-60, -10, -1, 0, 2].map { from -> [String: Any] in
                    let origin = item.start.addingDays(from)!
                    return ["origin": origin.iso8601, "value": fraction(item.progress(from: origin, on: today))]
                }])
        }
    }

    let japanese = Locale(identifier: "ja_JP")
    let typed = ["0", "7", " 14 ", "007", "365000", "365,000", "365001", "1,000", "1,00", "10,00", "-1", "+1", "1.0", "1e3", "７", "１４", "", " ", "七", "7日", "99999999999999999999"]
    let days = typed.map { text -> [String: Any] in
        var edits = CountdownReminderDayEdits()
        return ["text": text, "days": null(edits.enter(text, at: 0, locale: japanese))]
    }
    let fires = [("2028-03-01", 1, 20, 0), ("2028-01-01", 0, 0, 0), ("2032-04-08", 7, 23, 59), ("2032-04-08", 36_500, 20, 0), ("2032-04-08", 365_001, 20, 0), ("2032-04-08", 1, 24, 0)]
        .map { start, before, hour, minute -> [String: Any] in
            let at = CountdownReminder(daysBefore: before, hour: hour, minute: minute).fireDate(start: day(start))
            return ["start": start, "daysBefore": before, "hour": hour, "minute": minute, "at": null(at.map { Int($0.timeIntervalSince1970) })]
        }

    let published = [
        event(2031, "notice-a", "試験発表", "行事メモ", [["2032-03-01"]]), event(2031, "exam-a", "架空後期試験", "テスト", [["2032-03-15", "2032-03-17"]]),
        event(2032, "notice-b", " 試験発表 ", "行事メモ", [["2032-05-20"]]), event(2032, "notice-c", "試験発表", "行事メモ", [["2032-05-25", "2032-05-26"]]),
        event(2032, "notice-d", "試験発表", "行事メモ", [["2032-05-25"]]), event(2032, "notice-e", "架空試験発表会", "行事", [["2032-05-30"]]),
        event(2032, "exam-b", "架空前期中間試験", "テスト", [["2032-06-07", "2032-06-08"], ["2032-06-10", "2032-06-11"]]),
        event(2032, "exam-c", "架空重複試験", "テスト", [["2032-06-11", "2032-06-12"]]), event(2032, "return-b", "架空返却", "テスト返却", [["2032-06-21"]])
    ]
    let coverages: [(String, CountdownAnnouncementCoverage)] = [("Missing", .missing), ("Checking", .checking), ("Unavailable", .unavailable)]
    var origins: [[String: Any]] = []
    for exam in ["2032-03-15", "2032-03-31", "2032-04-01", "2032-04-20", "2032-05-20", "2032-05-21", "2032-05-31", "2032-06-07", "2032-06-25", "2032-06-26", "2032-07-31"] {
        for complete in [[], [2031], [2032], [2031, 2032]] as [[Int]] {
            for (name, coverage) in coverages {
                let origin = CountdownProgressOrigin.announcement(before: day(exam), events: published, completeYears: Set(complete)) { _ in coverage }
                let state: String; var source: Any = NSNull()
                switch origin {
                case .pending: state = "Pending"
                case .checking: state = "Checking"
                case .unavailable: state = "Unavailable"
                case .unset: state = "Unset"
                case .announcement(_, let reference): state = "Announcement"; source = reference.key
                case .custom: state = "Custom"
                }
                origins.append(["exam": exam, "complete": complete, "coverage": name, "state": state, "date": null(origin.date?.iso8601), "source": source])
            }
        }
    }
    let scope = String(repeating: "a", count: 64)
    let periods = ["2032-06-06", "2032-06-07", "2032-06-09", "2032-06-10", "2032-06-11", "2032-06-12", "2032-06-21"].map { text -> [String: Any] in
        let (key, start) = CountdownExamProgressKey.forClass(scope: scope, day: day(text), events: published)
        let exam: Any
        if case .classPeriod(_, let reference) = key { exam = reference.key } else { exam = NSNull() }
        return ["day": text, "exam": exam, "start": start.iso8601]
    }

    // Deterministic combinations of the settings that decide the order, the Home rows and the notices.
    let states: [(String, CountdownAvailability)] = [("Available", .available), ("PreviousResult", .previousResult), ("SourcePending", .sourcePending),
        ("MissingEvent", .missingEvent), ("ChangesUnconfirmed", .changesUnconfirmed), ("NoExam", .noExam)]
    let starts = ["2032-06-01", "2032-06-05", "2032-06-07", "2032-06-08", "2032-06-14", "2032-06-21", "2032-07-20"]
    let now = day("2032-06-07").dateInJapan(hour: 12, minute: 0)!
    let lists = (0..<12).map { list -> [String: Any] in
        var inputs: [[String: Any]] = []
        let cards = (0..<8).map { index -> CountdownCard in
            let seed = list * 8 + index
            let id = UUID(uuidString: String(format: "00000000-0000-4000-8000-%012X", (seed * 7919) % 65_536))!
            let (name, state) = states[(seed * 5 + list) % states.count]
            let start = day(starts[(seed * 3 + list) % starts.count])
            let item: CountdownDates? = seed % 11 == 10 ? nil : dates("架空予定\(index)", [[start.iso8601, start.addingDays(seed % 4)!.iso8601]])
            var preferences = CountdownPreferences()
            preferences.showsOnHome = seed % 7 != 6
            preferences.lookahead = [.always, .week, .fortnight, .month][seed % 4]
            preferences.notifications = seed % 3 != 2
            preferences.reminders = [.init(daysBefore: seed % 2, hour: 12, minute: 0), .init(daysBefore: 7, hour: 12, minute: 1)]
            let reference: CountdownEventReference? = seed % 2 == 0 ? .init(year: 2032, eventID: "event-\(index)") : nil
            let fresh: Int? = reference == nil || seed % 5 == 0 ? nil : [-1, 0, 1][seed % 3]
            inputs.append(["id": id.uuidString, "state": name, "dates": null(item.map(json)), "home": preferences.showsOnHome, "lookahead": preferences.lookahead.rawValue,
                "notifications": preferences.notifications, "reminders": preferences.reminders.map { [$0.daysBefore, $0.hour, $0.minute] as [Int] },
                "event": null(reference?.eventID), "freshSeconds": null(fresh)])
            return CountdownCard(id: id, title: "架空予定\(index)", dates: item, preferences: preferences, availability: state, reference: reference,
                publicSourceFreshUntil: fresh.map { now.addingTimeInterval(Double($0)) })
        }
        let today = day("2032-06-07")
        return ["cards": inputs, "today": today.iso8601, "now": Int(now.timeIntervalSince1970),
            "sorted": CountdownCard.sorted(cards, today: today).map(\.id.uuidString), "home": CountdownCard.home(cards, today: today).map(\.id.uuidString),
            "finished": cards.filter { $0.isFinished(on: today) }.map(\.id.uuidString),
            "notices": CountdownNotice.planned(for: cards, at: now).map { "\($0.targetID.uuidString) \(Int($0.fireAt.timeIntervalSince1970))" }.sorted()]
    }
    return ["phases": phases, "days": days, "fires": fires, "events": published.map(json), "origins": origins, "periods": periods, "lists": lists]
}
