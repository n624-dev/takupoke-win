import Foundation

// Fictional subjects only. The short link paths are fictional too; the real ones never appear in source.
private func null(_ value: Any?) -> Any { value ?? NSNull() }

func exportSyllabusCases() throws -> [String: Any] {
    typealias Subject = SyllabusData.Subject
    func subject(_ code: String, _ name: String, _ grades: [Int] = [3], parameter: String = "subject_code", year: Int = 2030) -> Subject {
        .init(subjectCode: code, linkParameter: parameter, name: name, category: "専門", requirement: "必修", grades: grades, quarters: ["1Q", "3Q"], linkYear: year)
    }
    let data = try SyllabusData(schemaVersion: 2, schoolId: 40, departments: [
        .init(departmentId: "37", openingYear: 2032, subjects: [
            subject("9001", "架空科目Ⅰ"), subject("9002", "架空演習", parameter: "subject_id", year: 2029), subject("9101", "架空体育", [2], year: 2031),
            subject("9102", "架空体育"), subject("9102", "架空体育", [4]), subject("9103", "架空実験（前半）", [3, 4]), subject("9104", "架空実験 （後半）", [4]), subject("9105", "架空論(A/B)", [3])]),
        .init(departmentId: "51", openingYear: 2032, subjects: [
            subject("9201", "架空芸術（音楽）", [1]), subject("9202", "架空芸術（美術）", [1]), subject("9203", "架空芸術（書道）", [1]), subject("9204", "架空芸術論", [1])]),
        .init(departmentId: "38", openingYear: 2032, subjects: [subject("9301", "架空特論", [1, 2])])]).validated()
    func json(_ value: SyllabusDestination) -> [String: Any] {
        switch value {
        case .subject(let url): return ["kind": "Subject", "urls": [url.absoluteString]]
        case .candidates(let list): return ["kind": "Candidates", "urls": list.map(\.url.absoluteString), "names": list.map(\.name)]
        case .subjectList(let url): return ["kind": "SubjectList", "urls": [url.absoluteString]]
        case .needsData(let url): return ["kind": "NeedsData", "urls": [url.absoluteString]]
        case .needsDepartment: return ["kind": "NeedsDepartment", "urls": [String]()]
        }
    }
    let names = ["架空科目Ⅰ", " 架空科目I ", "架空演習", "架空体育", "架空実験", "架空実験(前半)", "架空論（A/B）", "架空論", "架空芸術", "架空芸術（美術・書道）", "架空芸術（ 美術、書道 ）", "架空芸術（書道，工芸）",
                 "架空芸術（音楽）", "架空芸術（）", "（音楽）", "架空芸術論", "架空特論", "架空活動", "", "　"]
    var lookups: [[String: Any]] = []
    for name in names { for cls in ["3_IT", "4_IT", "5_IT", "1_2", "AI_1", "unknown"] { for (department, year) in [("37", 2032), ("51", 2032), ("38", 2032), ("37", 2033), ("36", 2032)] {
        lookups.append(["subject": name, "class": cls, "department": department, "year": year,
            "expected": json(SyllabusLookup.destination(subject: name, className: cls, departmentID: department, schoolYear: year, data: data))])
    } } }
    let without = ["37", "", "999"].map { ["department": $0, "expected": json(SyllabusLookup.destination(subject: "架空科目Ⅰ", className: "3_IT", departmentID: $0, schoolYear: 2032, data: nil))] as [String: Any] }

    let base: [String: Any] = ["subjectCode": "9001", "linkParameter": "subject_code", "name": "架空科目Ⅰ", "category": "専門", "requirement": "必修", "grades": [3], "quarters": ["1Q"], "linkYear": 2030, "teachers": [String]()]
    func file(_ edit: [String: Any?] = [:], department: [String: Any] = [:], root: [String: Any] = [:], copies: Int = 1) -> [String: Any] {
        var row = base; for (key, value) in edit { if let value { row[key] = value } else { row.removeValue(forKey: key) } }
        let group = (["departmentId": "37", "openingYear": 2032, "subjects": [row]] as [String: Any]).merging(department) { $1 }
        return (["schemaVersion": 2, "schoolId": 39, "departments": Array(repeating: group, count: copies)] as [String: Any]).merging(root) { $1 }
    }
    let files: [[String: Any]] = [file(), file(["teachers": nil]), file(["teachers": ["架空教員A", "架空教員B"]]), file(["teachers": ["架空教員A", "架空教員A"]]), file(["teacher": "架空教員"]), file(["grades": [Int]()]), file(["grades": [6]]), file(["grades": [3, 2]]), file(["grades": [3, 3]]), file(["grades": [1, 5]]),
        file(["quarters": [String]()]), file(["quarters": ["2Q", "1Q"]]), file(["quarters": ["5Q"]]), file(["quarters": nil]), file(["grades": nil]), file(["name": nil]), file(["linkYear": nil]),
        file(["linkParameter": "subject"]), file(["subjectCode": "../x"]), file(["subjectCode": ""]), file(["subjectCode": "a_-Z9"]), file(["subjectCode": String(repeating: "9", count: 33)]),
        file(["subjectCode": "9001\n"]), file(["name": " 架空科目Ⅰ"]), file(["name": "架空\u{7}科目"]), file(["name": String(repeating: "あ", count: 200)]), file(["name": String(repeating: "あ", count: 201)]),
        file(["name": String(repeating: "か\u{3099}", count: 200)]), file(["category": ""]), file(["requirement": String(repeating: "あ", count: 41)]), file(["linkYear": 1989]), file(["linkYear": 2100]), file(["linkYear": 2101]),
        file(department: ["departmentId": "ab"]), file(department: ["departmentId": "1234567"]), file(department: ["openingYear": 1800]), file(department: ["subjects": [Any]()]),
        file(root: ["schemaVersion": 1]), file(root: ["schoolId": 0]), file(root: ["departments": [Any]()]), file(copies: 2)]
    let validation = try files.map { value -> [String: Any] in
        let bytes = try JSONSerialization.data(withJSONObject: value)
        return ["file": value, "valid": (try? JSONDecoder().decode(SyllabusData.self, from: bytes).validated()) != nil]
    }

    let hrefs = ["https://l.n624.jp/fictional-syllabus", "https://l.n624.jp/fictional-syllabus?keep=1&year=1999&department_id=1", "https://l.n624.jp/fictional-syllabus?a=b%20c&x", "https://l.n624.jp/fictional/deeper?",
        "http://l.n624.jp/fictional-syllabus", "https://example.invalid/fictional-syllabus", "https://user:secret@l.n624.jp/fictional-syllabus", "https://l.n624.jp:8443/fictional-syllabus", "https://l.n624.jp:443/fictional-syllabus",
        "https://l.n624.jp/fictional-syllabus#part", "https://l.n624.jp/", "https://l.n624.jp", "https://l.n624.jp/?a=1", "https://L.N624.JP.example.invalid/x", "https://l.n624.jp.example.invalid/x"]
    var links: [[String: Any]] = []
    for id in [SyllabusLinkPolicy.linkID, "fictional-other"] { for href in hrefs { for (department, year) in [("49", 2033), ("", 2033), ("unknown", 2033), ("49", 1899), ("49", 10_000)] {
        let item = LinkItem(id: id, categoryId: "fictional", label: "架空シラバス", href: href, color: "sky", visible: true, sortOrder: 0, recommended: false, recommendationOrder: 0, searchAliases: [], searchTerms: "架空")
        links.append(["id": id, "href": href, "department": department, "year": year,
            "expected": SyllabusLinkPolicy.resolve(item: item, original: URL(string: href)!, departmentID: department, year: year).absoluteString])
    } } }
    let pages = ["https://syllabus.kosen-k.go.jp/Pages/PublicSyllabus?a=1", "https://syllabus.kosen-k.go.jp/Pages/PublicSubjects", "http://syllabus.kosen-k.go.jp/Pages/PublicSyllabus", "https://example.invalid/Pages/PublicSyllabus",
        "https://syllabus.kosen-k.go.jp/Pages/Other", "https://user@syllabus.kosen-k.go.jp/Pages/PublicSyllabus", "https://syllabus.kosen-k.go.jp:444/Pages/PublicSubjects", "https://syllabus.kosen-k.go.jp/Pages/PublicSyllabusX"]
        .map { ["url": $0, "allowed": SyllabusLookup.allowed(URL(string: $0)!)] as [String: Any] }
    let grades = ["3_IT", "1_2", "5_CN", "AI_1", "AI_2", "AI_3", "6_IT", "0_IT", "IT", "3", "3_", "_3", "", "12_IT"].map { ["class": $0, "grade": null(SyllabusLookup.grade(of: $0))] as [String: Any] }
    return ["data": try JSONSerialization.jsonObject(with: JSONEncoder().encode(data)), "lookups": lookups, "without": without, "validation": validation, "links": links, "pages": pages, "grades": grades,
        "departments": SyllabusLinkPolicy.departments.map { ["id": $0.id, "name": $0.name] }]
}
