using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace CampusCommons.Webcam
{
    internal sealed class StudyStartupDiagnostics
    {
        static readonly Dictionary<string, string> Stages = new Dictionary<string, string>
        {
            {"launch", "로컬 모델 실행"}, {"python", "Python 실행 환경 확인"},
            {"dependencies", "PyTorch와 QEV 불러오기"}, {"device", "연산 장치 확인"},
            {"weights_cpu", "모델 파일 불러오기 (CPU)"}, {"weights_cuda", "모델 파일 불러오기 (CUDA)"},
            {"weights_mps", "모델 파일 불러오기 (Mac GPU)"}, {"accelerator", "Mac GPU로 모델 전송"},
            {"prime", "첫 웹캠 판정 준비"}, {"validate", "QEV 속도 모드 확인"}, {"bind", "로컬 통신 포트 열기"},
            {"capture", "화면 캡처 구성 확인"}, {"listening", "Unity와 로컬 모델 연결 확인"}
        };
        readonly Action<string> log;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly StringBuilder history = new StringBuilder();
        readonly string id = Guid.NewGuid().ToString("N").Substring(0, 8);
        string stage = "launch";
        string cause;

        public StudyStartupDiagnostics(string environment, Action<string> log)
        {
            this.log = log;
            Record("begin " + environment);
        }

        public int Seconds => (int)clock.Elapsed.TotalSeconds;
        public bool MissingComponent { get; private set; }
        public string Stage => Stages[stage];
        public string Report => history.ToString();

        public void Record(string detail)
        {
            string line = $"STUDY_STARTUP [{id}] +{Seconds}s {detail}";
            history.AppendLine(line);
            log(line);
        }

        public void Accept(string line)
        {
            if (line.StartsWith("STUDY_STAGE ", StringComparison.Ordinal))
            {
                string next = line.Substring(12);
                if (!Stages.ContainsKey(next) || next == stage) return;
                stage = next;
                Record("stage=" + stage);
            }
            else if (line.StartsWith("STUDY_ERROR ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ');
                if (parts.Length != 3 || !System.Text.RegularExpressions.Regex.IsMatch(parts[2], @"^[A-Za-z_][A-Za-z0-9_]{0,63}$")) return;
                switch (parts[1])
                {
                    case "dependency": cause = "필요한 Python 라이브러리를 불러오지 못했습니다."; break;
                    case "missing": cause = "필요한 실행 파일 또는 모델 파일을 찾지 못했습니다."; break;
                    case "memory": cause = "모델이 사용할 메모리가 부족합니다."; break;
                    case "denied": cause = "운영체제가 접근을 거부했습니다."; break;
                    case "port": cause = "로컬 통신 포트가 이미 사용 중입니다."; break;
                    case "exception": cause = "실행 오류가 발생했습니다."; break;
                    default: return;
                }
                MissingComponent = parts[1] == "missing" || parts[1] == "dependency";
                cause += " (" + parts[2] + ")";
                Record("stage=" + stage + " cause=" + parts[1] + " type=" + parts[2]);
            }
        }

        public string Failure(string eventCode, string explanation, string detail)
        {
            Record("failed=" + eventCode + " stage=" + stage + " " + detail);
            return Stage + " 단계 · " + (cause ?? explanation);
        }
    }
}
