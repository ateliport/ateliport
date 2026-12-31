use serde::{Deserialize, Serialize};

macro_rules! error_codes {
    ($($code:ident: $meaning:literal, $auto:literal;)*) => {
        /// 오류 번호. 화면에는 번호만 띄우지 않고 무슨 일인지와 자동으로 한 일을 함께 적는다.
        #[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
        pub enum ErrorCode {
            $($code,)*
            /// 상대가 더 새 버전이라 모르는 번호.
            #[serde(other)]
            Unknown,
        }

        impl ErrorCode {
            pub const ALL: &'static [ErrorCode] = &[$(ErrorCode::$code,)*];

            pub fn meaning(self) -> &'static str {
                match self { $(Self::$code => $meaning,)* Self::Unknown => "알 수 없는 오류" }
            }

            pub fn automatic_action(self) -> &'static str {
                match self { $(Self::$code => $auto,)* Self::Unknown => "없음" }
            }
        }
    };
}

error_codes! {
    N01: "본체를 찾지 못함", "5초부터 1분까지 간격을 늘리며 다시 찾음";
    N02: "중계 서버를 거쳐 느림", "연결은 유지하고 표시";
    N03: "주 버전이 다름", "연결하지 않고 업데이트 안내";
    N04: "다른 노트북이 연결 중", "기다림, \"가져오기\" 단추 표시";
    N05: "Tailscale 로그인이 끝났거나 곧 끝남", "로그인 창 열기, 끝나기 30일 전부터 알림";
    A01: "허용하지 않은 기기", "본체에 허용 창을 띄움";
    A02: "기기 열쇠가 바뀜", "거부하고 다시 허용하도록 안내";
    D01: "가상 모니터를 켜지 못함", "실제 모니터로 연결";
    D02: "원래 배치로 복원 실패", "다음 복원 단계 시도";
    V01: "캡처가 끊김", "다시 만들기, 5초 안에 안 되면 엔진 다시 시작";
    V02: "압축기를 쓸 수 없음", "AV1, H.264 순으로 바꿈";
    V03: "노트북이 영상을 풀지 못함", "코덱을 바꾸고 새 기준 화면 요청";
    S01: "소리 장치 없음", "화면은 계속, 장치가 생기면 다시 연결";
    U01: "본체에 장치 드라이버가 없음", "필요한 드라이버를 안내";
    U02: "장치 연결 실패", "두 번 더 시도한 뒤 그 장치만 멈춤";
    U03: "방화벽이 너무 넓게 열림", "USB를 넘기지 않음";
    F01: "용량 부족", "시작하지 않고 필요한 용량 표시";
    F02: "조각이 깨짐", "그 조각만 다시 받음";
    F03: "사용할 수 없는 이름", "그 파일만 빼고 목록으로 알림";
    E01: "엔진이 하루 두 번 시작 실패", "그날은 지금 방식으로 연결";
}
