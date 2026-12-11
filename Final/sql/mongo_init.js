const hg = db.getSiblingDB("halligalli");

if (!hg.getCollectionNames().includes("match_logs")) {
  hg.createCollection("match_logs");
  print("match_logs 컬렉션을 만들었습니다.");
} else {
  print("match_logs 컬렉션이 이미 있습니다.");
}

// 판 하나 = 문서 하나. MySQL matches.id 와 같은 번호가 두 번 들어가지 않게.
hg.match_logs.createIndex({ match_id: 1 }, { unique: true, name: "uq_match_id" });

print("인덱스 목록 :");
printjson(hg.match_logs.getIndexes().map(i => i.name));   // [ '_id_', 'uq_match_id' ]
print("문서 수 : " + hg.match_logs.countDocuments());
