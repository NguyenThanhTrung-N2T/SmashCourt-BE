# Dashboard "Vận hành" của bản deploy (Epic 6C, gói 6C-3a; P6-49): 3 dashboard BE / TADSS / AI nối với nhau bằng link như 3 tab.
# Nguồn chuẩn là file này (không sửa JSON trên Grafana rồi quên đưa về); grafana_cloud.py dựng JSON, kiểm và đẩy lên Grafana Cloud.
# Mỗi panel có mô tả 6 ý (P6-49, plan 6C Mục 5.1): đo gì, đơn vị, cách đọc, ngưỡng + nguồn ngưỡng, metric nguồn, mã test.
#
# Bố cục chung của cả 3 tab (đọc từ trên xuống, chuyển tab vẫn cùng thứ tự):
#   1. Hàng KPI (luôn hiện): 6 ô bằng nhau — Sẵn sàng, Phiên bản, Khởi động, rồi 3 con số chính của service, có đường xu hướng.
#   2. Các nhóm chi tiết có tiêu đề (hàng chia đều độ rộng): lưu lượng/độ trễ, nghiệp vụ hoặc phụ thuộc, tài nguyên.
#   3. "Log" và "Cách đọc" thu gọn mặc định, bấm mới mở.
# Request và độ trễ bỏ /health (Docker và Alloy gọi liên tục, không phải người dùng).
from dataclasses import dataclass, field

TAG = "smashcourt-van-hanh"
FOLDER_TITLE = "SmashCourt - Vận hành"

# Tên metric trên Grafana Cloud (OTLP ⇒ Prometheus: dấu chấm thành gạch dưới, đơn vị giây thêm _seconds, counter thêm _total)
# và instrument gốc. grafana_cloud.py check từ chối PromQL dùng metric ngoài danh sách này (OB-BE-3).
KNOWN_METRICS = {
    # BE + AI: ASP.NET Core / FastAPI (semconv HTTP ổn định)
    "http_server_request_duration_seconds": "http.server.request.duration (BE: Microsoft.AspNetCore.Hosting; AI: opentelemetry-instrumentation-fastapi)",
    "http_client_request_duration_seconds": "http.client.request.duration (BE: System.Net.Http; AI: opentelemetry-instrumentation-httpx)",
    # BE: Npgsql
    "db_client_connections_usage": "db.client.connections.usage (Npgsql 8)",
    "db_client_connections_max": "db.client.connections.max (Npgsql 8)",
    # BE: runtime .NET (OpenTelemetry.Instrumentation.Runtime)
    "process_runtime_dotnet_gc_heap_size_bytes": "process.runtime.dotnet.gc.heap.size",
    "process_runtime_dotnet_thread_pool_queue_length": "process.runtime.dotnet.thread_pool.queue.length",
    # BE: mạch ngắt lệnh đánh giá cọc (Integrations/Tadss/TadssCircuit, meter SmashCourt.Tadss, P6-57)
    "smashcourt_tadss_circuit_state": "smashcourt.tadss.circuit.state",
    "smashcourt_tadss_circuit_transitions_total": "smashcourt.tadss.circuit.transitions",
    # BE: kiểm tính đúng dữ liệu đặt sân (Jobs/BookingInvariantJob, meter SmashCourt.Booking)
    "smashcourt_booking_invariant_violations": "smashcourt.booking.invariant_violations",
    "smashcourt_booking_invariant_checked_bookings": "smashcourt.booking.invariant_checked_bookings",
    "smashcourt_booking_invariant_checks_total": "smashcourt.booking.invariant_checks",
    # BE: counter nghiệp vụ (Infrastructure/Telemetry/BookingFlowMetrics, meter SmashCourt.Booking)
    "smashcourt_booking_deposit_decisions_total": "smashcourt.booking.deposit_decisions",
    "smashcourt_payment_results_total": "smashcourt.payment.results",
    "smashcourt_booking_expirations_total": "smashcourt.booking.expirations",
    # TADSS (TADSS.Application/Common/TadssMetricNames)
    "tadss_decisions_total": "tadss.decisions",
    "tadss_fallbacks_total": "tadss.fallbacks",
    "tadss_decision_duration_milliseconds": "tadss.decision.duration",
    "tadss_circuit_state": "tadss.circuit.state",
    "tadss_cache_requests_total": "tadss.cache.requests",
    "tadss_pending_approvals": "tadss.pending_approvals",
    "tadss_shadow_executions_total": "tadss.shadow.executions",
    "tadss_shadow_dropped_total": "tadss.shadow.dropped",
    # TADSS: theo dõi song song chiến lược cọc (P6-88, plan 6D-C Mục 3.7)
    "tadss_decision_deposit_rate": "tadss.decision.deposit_rate",
    "tadss_shadow_comparisons_total": "tadss.shadow.comparisons",
    "tadss_shadow_deposit_rate_delta": "tadss.shadow.deposit_rate_delta",
    # AI (app/services/telemetry.py)
    "gemini_request_duration_seconds": "gemini.request.duration",
    "gemini_tokens_total": "gemini.tokens",
    # Alloy: cAdvisor + blackbox (deploy/docker-compose.yml, configs.alloy)
    "container_cpu_usage_seconds_total": "cAdvisor",
    "container_memory_working_set_bytes": "cAdvisor",
    "container_start_time_seconds": "cAdvisor",
    "probe_success": "blackbox (health)",
    "probe_duration_seconds": "blackbox (health)",
}

NOT_HEALTH = 'http_route!~"/health.*"'
NO_REQUESTS = "Chưa có ai dùng"
TADSS_OFF = "Chưa có đơn đặt online"
# Khớp DepositJournal.Marker của BE (test DepositJournalDashboardTests khóa): panel "Nhật ký quyết định cọc" lọc theo chuỗi này
DEPOSIT_JOURNAL_MARKER = "Nhật ký cọc:"
# Log OTLP mang theo mọi tham số của câu log (BookingId=…, _OriginalFormat_=…, scope_name=…) nên panel in mỗi ý hai lần: chỉ giữ nhãn cần cho màu mức log
LOG_LINE_ONLY = "| keep service_name, detected_level"


def _vn(expr: str, label: str, names: dict[str, str], target: str) -> str:
    """Thêm nhãn `target` mang chữ dễ hiểu của nhãn kỹ thuật `label` để dùng trong chú giải; giá trị không có trong `names` giữ nguyên"""
    result = f'label_replace({expr}, "{target}", "$1", "{label}", "(.*)")'
    for value, text in names.items():
        result = f'label_replace({result}, "{target}", "{text}", "{label}", "{value}")'
    return result


STRATEGY_NAMES = {
    "DefaultDecisionStrategy": "Default",
    "RiskAdjustedDecisionStrategy": "RiskAdjusted",
    "MockAlternativeDecisionStrategy": "MockAlternative (đối chứng)",
}


@dataclass
class Description:
    what: str
    unit: str
    read: str
    threshold: str
    source: str
    tests: str

    def render(self) -> str:
        # Người xem có thể không làm kỹ thuật: chỉ hiện bốn ý viết bằng lời thường. source và tests chỉ để người bảo trì tra trong mã
        return "\n\n".join([
            f"**Ô này cho biết:** {self.what}",
            f"**Đơn vị:** {self.unit}",
            f"**Đọc thế nào:** {self.read}",
            f"**Khi nào cần lo:** {self.threshold}",
        ])


@dataclass
class Panel:
    title: str
    kind: str  # stat | timeseries | state-timeline | logs
    targets: list[tuple[str, str]]  # (biểu thức, nhãn chú giải)
    unit: str
    description: Description
    width: int = 8
    height: int = 8
    thresholds: list[tuple[float, str]] = field(default_factory=list)  # (từ giá trị, màu); có ⇒ ô KPI tô màu theo ngưỡng
    text_mode: str = "value"  # stat: value | name (hiện nhãn, vd tag image) | value_and_name
    mappings: list[dict] = field(default_factory=list)
    soft_max: float | None = None  # trục Y từ 0 tới giá trị này (tự giãn khi vượt): tỉ lệ 0 % không bị vẽ trục vô nghĩa
    sparkline: bool = False  # stat: vẽ đường xu hướng mờ phía sau con số
    no_value: str = ""  # chữ hiện khi chưa có số liệu (thay "No data"), nói rõ vì sao
    instant: bool = False  # stat: truy vấn tức thời (chỉ chuỗi còn sống lúc xem), không cả khoảng thời gian của dashboard


@dataclass
class Section:
    title: str | None  # None: hàng KPI đầu trang, không có tiêu đề nhóm
    panels: list[Panel]
    collapsed: bool = False


@dataclass
class Dashboard:
    uid: str
    title: str
    guide: str  # nội dung nhóm thu gọn "Cách đọc tab này"
    sections: list[Section]

    @property
    def panels(self) -> list[Panel]:
        return [panel for section in self.sections for panel in section.panels]


# ── Khối dùng chung ──────────────────────────────────────────────────────────

KPI_WIDTH = 4
KPI_HEIGHT = 4


def _kpi_identity(job: str, container: str) -> list[Panel]:
    """3 ô đầu hàng KPI, giống nhau ở mọi tab: sẵn sàng, phiên bản, khởi động"""
    return [
        Panel(
            "Sẵn sàng",
            "stat",
            [(f'max(probe_success{{job="integrations/blackbox/{job}"}})', "")],
            "none",
            Description(
                what="Dịch vụ có đang chạy và trả lời không (kiểm mỗi phút).",
                unit="SẴN SÀNG hoặc LỖI.",
                read="Xanh là ổn. Đỏ là dịch vụ đã dừng. 'Mất số liệu' là máy chủ đang tắt.",
                threshold="Đỏ quá 2 phút thì hệ thống gửi email cảnh báo.",
                source="probe_success (Alloy prometheus.exporter.blackbox)",
                tests="OPS-04",
            ),
            width=KPI_WIDTH,
            height=KPI_HEIGHT,
            thresholds=[(0, "red"), (1, "green")],
            mappings=[{"type": "value", "options": {"0": {"text": "LỖI"}, "1": {"text": "SẴN SÀNG"}}}],
            no_value="Mất số liệu",
        ),
        Panel(
            "Phiên bản",
            "stat",
            # Chỉ hiện tag (sha-<7>): tách phần sau dấu ':' của nhãn image. Tức thời + topk(1) theo lúc khởi động: sau một lần CD, khoảng
            # thời gian của dashboard còn chuỗi của container cũ (image khác) ⇒ ô từng hiện hai tag (TADSS 04/11: sha-3b38baf sha-c5cc1a7)
            [(f'label_replace(topk(1, max by (image) (container_start_time_seconds{{name="{container}"}})), "tag", "$1", "image", ".*:(.*)")',
              "{{tag}}")],
            "none",
            Description(
                what="Bản phần mềm đang chạy.",
                unit="Mã ngắn của lần cập nhật (sha-…).",
                read="Khác bản mới nhất trên GitHub nghĩa là bản mới chưa được đưa lên.",
                threshold="Bản mới bị lỗi thì hệ thống tự quay về bản cũ.",
                source="container_start_time_seconds, nhãn image (Alloy prometheus.exporter.cadvisor)",
                tests="OPS-05, OPS-08",
            ),
            width=KPI_WIDTH,
            height=KPI_HEIGHT,
            text_mode="name",
            instant=True,
            no_value="Container không chạy",
        ),
        Panel(
            "Khởi động",
            "stat",
            [(f'max(container_start_time_seconds{{name="{container}"}}) * 1000', "")],
            "dateTimeFromNow",
            Description(
                what="Lần cuối dịch vụ được bật lại.",
                unit="Cách đây bao lâu.",
                read="Bật lại sau mỗi lần cập nhật là bình thường.",
                threshold="Tự bật lại liên tục mà không có cập nhật nào: dịch vụ đang bị sập.",
                source="container_start_time_seconds (cAdvisor)",
                tests="OPS-09",
            ),
            width=KPI_WIDTH,
            height=KPI_HEIGHT,
            no_value="Container không chạy",
        ),
    ]


def _kpi_http(job: str, tests: str, p95_thresholds: list[tuple[float, str]], p95_source: str) -> list[Panel]:
    """3 ô KPI lưu lượng của service HTTP (BE, AI): request/phút, lỗi 5xx, p95"""
    sel = f'job="{job}",{NOT_HEALTH}'
    return [
        Panel(
            "Request / phút",
            "stat",
            [(f"sum(rate(http_server_request_duration_seconds_count{{{sel}}}[5m])) * 60", "")],
            "reqpm",
            Description(
                what="Số yêu cầu người dùng gửi tới mỗi phút.",
                unit="Yêu cầu mỗi phút.",
                read="0 là lúc không ai dùng. Các ô lỗi và tốc độ chỉ có ý nghĩa khi số này lớn hơn 0.",
                threshold="Không có mức cảnh báo.",
                source="http_server_request_duration_seconds_count",
                tests=tests,
            ),
            width=KPI_WIDTH,
            height=KPI_HEIGHT,
            sparkline=True,
            no_value="0",
        ),
        Panel(
            "Lỗi 5xx",
            "stat",
            [(
                f'(sum(rate(http_server_request_duration_seconds_count{{{sel},http_response_status_code=~"5.."}}[5m])) or vector(0))'
                f" / clamp_min(sum(rate(http_server_request_duration_seconds_count{{{sel}}}[5m])), 1e-9)",
                "",
            )],
            "percentunit",
            Description(
                what="Tỉ lệ yêu cầu bị lỗi do phía hệ thống.",
                unit="Phần trăm, trong 5 phút gần nhất.",
                read="0 % là ổn.",
                threshold="Vàng khi trên 1 %, đỏ khi trên 5 %. Đỏ kéo dài 5 phút thì gửi email.",
                source="http_server_request_duration_seconds_count, nhãn http_response_status_code",
                tests=tests,
            ),
            width=KPI_WIDTH,
            height=KPI_HEIGHT,
            thresholds=[(0, "green"), (0.01, "yellow"), (0.05, "red")],
            sparkline=True,
            no_value="0 %",
        ),
        Panel(
            "Độ trễ p95",
            "stat",
            [(f"histogram_quantile(0.95, sum by (le) (rate(http_server_request_duration_seconds_bucket{{{sel}}}[5m])))", "")],
            "s",
            Description(
                what="Tốc độ trả lời: 95 % yêu cầu xong nhanh hơn con số này.",
                unit="Giây.",
                read="Càng thấp càng tốt. Lúc ít người dùng con số này nhảy nhiều, chưa chắc là chậm.",
                threshold=p95_source,
                source="http_server_request_duration_seconds_bucket",
                tests=tests,
            ),
            width=KPI_WIDTH,
            height=KPI_HEIGHT,
            thresholds=p95_thresholds,
            sparkline=True,
            no_value="Chưa có",
        ),
    ]


def _traffic_section(job: str, tests: str) -> Section:
    sel = f'job="{job}",{NOT_HEALTH}'
    return Section("Lưu lượng và độ trễ theo endpoint", [
        Panel(
            "Request theo endpoint",
            "timeseries",
            [(f"sum by (http_route) (rate(http_server_request_duration_seconds_count{{{sel}}}[5m])) * 60", "{{http_route}}")],
            "reqpm",
            Description(
                what="Số yêu cầu mỗi phút, tách theo từng chức năng (mỗi đường là một địa chỉ API).",
                unit="Yêu cầu mỗi phút.",
                read="Cho biết chức năng nào đang được dùng nhiều.",
                threshold="Không có mức cảnh báo.",
                source="http_server_request_duration_seconds_count, nhãn http_route",
                tests=tests,
            ),
            no_value=NO_REQUESTS,
        ),
        Panel(
            "Độ trễ p95 theo endpoint",
            "timeseries",
            [(f"histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{{{sel}}}[5m])))", "{{http_route}}")],
            "s",
            Description(
                what="Tốc độ trả lời của từng chức năng: 95 % yêu cầu nhanh hơn mức này.",
                unit="Giây.",
                read="Đường nào vọt lên là chức năng đó đang chậm.",
                threshold="Như ô 'Độ trễ p95' ở hàng trên.",
                source="http_server_request_duration_seconds_bucket, nhãn http_route",
                tests=tests,
            ),
            no_value=NO_REQUESTS,
        ),
        Panel(
            "Lỗi theo mã",
            "timeseries",
            [(
                f'sum by (http_response_status_code) (rate(http_server_request_duration_seconds_count{{{sel},http_response_status_code=~"4..|5.."}}[5m])) * 60',
                "{{http_response_status_code}}",
            )],
            "reqpm",
            Description(
                what="Số yêu cầu bị lỗi, tách theo loại lỗi.",
                unit="Yêu cầu mỗi phút.",
                read="Mã bắt đầu bằng 4 thường do người dùng (hết phiên đăng nhập, nhập sai), lác đác là bình thường. Mã bắt đầu bằng 5 là lỗi của hệ thống.",
                threshold="Có mã bắt đầu bằng 5 thì cần xem log.",
                source="http_server_request_duration_seconds_count, nhãn http_response_status_code",
                tests=tests,
            ),
            no_value="Không có lỗi",
        ),
    ])


def _resource_panels(container: str, tests: str, width: int) -> list[Panel]:
    return [
        Panel(
            "CPU",
            "timeseries",
            [(f'sum(rate(container_cpu_usage_seconds_total{{name="{container}"}}[5m]))', "CPU")],
            "short",
            Description(
                what="Mức dùng bộ xử lý (CPU).",
                unit="Số lõi, 1 là một lõi chạy hết sức.",
                read="Tăng khi đông người dùng là bình thường.",
                threshold="Cao kéo dài lúc không ai dùng là bất thường.",
                source="container_cpu_usage_seconds_total (cAdvisor)",
                tests=tests,
            ),
            width=width,
            height=6,
        ),
        Panel(
            "RAM",
            "timeseries",
            [(f'max(container_memory_working_set_bytes{{name="{container}"}})', "RAM")],
            "bytes",
            Description(
                what="Bộ nhớ (RAM) đang dùng.",
                unit="Byte.",
                read="Đi ngang là ổn.",
                threshold="Tăng mãi không giảm: nghi bị rò bộ nhớ.",
                source="container_memory_working_set_bytes (cAdvisor)",
                tests=tests,
            ),
            width=width,
            height=6,
        ),
    ]


def _logs_section(service: str, tests: str) -> Section:
    return Section("Log Warning / Error", [
        Panel(
            "Log Warning / Error",
            "logs",
            [(f'{{service_name="{service}"}} | detected_level=~"warn|error|fatal|critical" {LOG_LINE_ONLY}', "")],
            "none",
            Description(
                what="Các dòng cảnh báo và lỗi mà dịch vụ ghi lại.",
                unit="Dòng, mới nhất ở trên.",
                read="Bấm vào một dòng để xem chi tiết.",
                threshold="Dùng khi các ô khác báo bất thường.",
                source=f'Loki, service_name="{service}"',
                tests=tests,
            ),
            width=24,
            height=12,
        ),
    ], collapsed=True)


# ── BE ───────────────────────────────────────────────────────────────────────

BE = Dashboard(
    uid="smashcourt-van-hanh-be",
    title="SmashCourt Vận hành - BE",
    guide=(
        "1. Tab này theo dõi phần lõi của hệ thống đặt sân (BE). Rê chuột vào ⓘ cạnh tên mỗi ô để đọc giải thích.\n"
        "2. **Hàng trên cùng**: 'Sẵn sàng' phải xanh. Các ô lỗi và tốc độ chỉ có ý nghĩa khi đang có người dùng.\n"
        "3. **Tính đúng dữ liệu đặt sân**: hệ thống tự kiểm dữ liệu 10 phút một lần; 0 lỗi là đúng.\n"
        "4. **Phụ thuộc**: TADSS (tính cọc) hoặc AI chậm, lỗi thì khách vẫn đặt sân được, chỉ là đơn online phải cọc 100 %.\n"
        "5. Số liệu gửi về mỗi phút nên có thể trễ 1–2 phút."
    ),
    sections=[
        Section(None, [
            *_kpi_identity("be", "smashcourt-be"),
            *_kpi_http(
                "smashcourt-be", "OB-BE-1",
                [(0, "green"), (0.5, "yellow"), (1, "red")],
                "Vàng khi trên 0,5 giây, đỏ khi trên 1 giây.",
            ),
        ]),
        _traffic_section("smashcourt-be", "OB-BE-1"),
        Section("Tính đúng dữ liệu đặt sân", [
            Panel(
                "Vi phạm tính đúng dữ liệu",
                "stat",
                [('sum(smashcourt_booking_invariant_violations{job="smashcourt-be"})', "vi phạm")],
                "none",
                Description(
                    what="Số chỗ dữ liệu đặt sân bị sai ở lần kiểm gần nhất. Hệ thống tự kiểm 10 phút một lần.",
                    unit="Số lỗi.",
                    read="0 là dữ liệu đúng. Khác 0 thì xem hai ô bên dưới để biết lỗi gì, ở đơn nào.",
                    threshold="Khác 0 thì gửi email cảnh báo.",
                    source="smashcourt_booking_invariant_violations (meter SmashCourt.Booking, BookingInvariantJob)",
                    tests="OB-BE-5, BE-IT-20",
                ),
                width=6,
                thresholds=[(0, "green"), (1, "red")],
                no_value="Chưa kiểm lần nào (10 phút kiểm một lần)",
                instant=True,
            ),
            Panel(
                "Lỗi dữ liệu đang có",
                "timeseries",
                # Chỉ loại lỗi đang khác 0, chú giải là tên dễ hiểu (nhãn rule_name do BE gắn từ InvariantRules.Titles); rule_name!="" bỏ chuỗi cũ chưa có tên
                [('max by (rule_name) (smashcourt_booking_invariant_violations{job="smashcourt-be",rule_name!=""}) > 0', "{{rule_name}}")],
                "none",
                Description(
                    what="Các loại lỗi dữ liệu đang có, ví dụ đơn đã xác nhận nhưng chưa thu đủ cọc, đơn đã hủy mà vẫn giữ sân.",
                    unit="Số đơn bị lỗi.",
                    read="Trống là không có lỗi. Sửa xong thì đường biến mất sau tối đa 10 phút.",
                    threshold="Có đường nào là có lỗi cần sửa.",
                    source="smashcourt_booking_invariant_violations, nhãn rule_name (tên lỗi) và rule (mã điều, dùng cho cảnh báo)",
                    tests="OB-BE-5",
                ),
                width=6,
                soft_max=1,
                no_value="Không có lỗi nào",
            ),
            Panel(
                "Đơn trong phạm vi soát",
                "stat",
                [('max(smashcourt_booking_invariant_checked_bookings{job="smashcourt-be"})', "đơn")],
                "none",
                Description(
                    what="Số đơn đã được kiểm ở lần gần nhất.",
                    unit="Đơn.",
                    read="0 đơn nghĩa là chưa có gì để kiểm, chưa chứng minh được dữ liệu đúng.",
                    threshold="Không có mức cảnh báo.",
                    source="smashcourt_booking_invariant_checked_bookings",
                    tests="OB-BE-5",
                ),
                width=6,
                no_value="Chưa có lượt kiểm",
                instant=True,
            ),
            Panel(
                "Lượt kiểm theo kết quả (1 giờ)",
                "timeseries",
                [(_vn('sum by (outcome) (increase(smashcourt_booking_invariant_checks_total{job="smashcourt-be"}[1h]))', "outcome",
                     {"clean": "sạch", "violations": "có lỗi", "error": "không kiểm được"}, "kq"), "{{kq}}")],
                "none",
                Description(
                    what="Số lần tự kiểm dữ liệu trong 1 giờ: sạch, có lỗi, hoặc không kiểm được.",
                    unit="Lần mỗi giờ, bình thường khoảng 6.",
                    read="'Không kiểm được' là không đọc được cơ sở dữ liệu.",
                    threshold="30 phút không kiểm được lần nào thì gửi email.",
                    source="smashcourt_booking_invariant_checks_total, nhãn outcome",
                    tests="OB-BE-5",
                ),
                width=6,
                no_value="Chưa có lượt kiểm",
            ),
            Panel(
                "Đơn đang vi phạm",
                "logs",
                [('{service_name="smashcourt-be"} |= "[Invariant]" | detected_level=~"warn|error"', "")],
                "none",
                Description(
                    what="Danh sách đơn đang có dữ liệu sai, kèm mã đơn và lý do.",
                    unit="Dòng, mới nhất ở trên.",
                    read="Dòng tổng mới nhất là các đơn còn sai. Tra mã đơn ở trang quản lý đặt sân rồi sửa theo lý do.",
                    threshold="Không có dòng nào là ổn.",
                    source='Loki, service_name="smashcourt-be", dòng có "[Invariant]" mức Warning trở lên (Jobs/BookingInvariantJob)',
                    tests="OB-BE-5",
                ),
                width=24,
            ),
        ]),
        Section("Nghiệp vụ đặt sân", [
            Panel(
                "Quyết định cọc theo nhánh (1 giờ)",
                "timeseries",
                [(_vn('sum by (branch) (increase(smashcourt_booking_deposit_decisions_total{job="smashcourt-be"}[1h]))', "branch", {
                    "tadss_deposit": "cọc theo TADSS",
                    "need_approval": "chờ Quản lý duyệt",
                    "rejected": "từ chối đơn",
                    "full_payment_fallback": "cọc 100 % do sự cố",
                    "confirm_without_online_payment": "thu hết tại quầy",
                }, "kq"), "{{kq}}")],
                "none",
                Description(
                    what="Số đơn đặt online trong 1 giờ, tách theo cách xử lý tiền cọc.",
                    unit="Đơn mỗi giờ.",
                    read="'Cọc 100 % do sự cố' tăng là TADSS đang gặp vấn đề, xem tab TADSS.",
                    threshold="Không có mức cảnh báo cố định.",
                    source="smashcourt_booking_deposit_decisions_total, nhãn branch (meter SmashCourt.Booking)",
                    tests="OB-BE-6",
                ),
                width=8,
                no_value="Chưa có đơn online",
            ),
            Panel(
                "Kết quả thanh toán từ cổng (1 giờ)",
                "timeseries",
                [(_vn('sum by (outcome) (increase(smashcourt_payment_results_total{job="smashcourt-be"}[1h]))', "outcome", {
                    "succeeded": "thành công",
                    "failed": "thất bại",
                    "already_recorded": "báo lặp, đã ghi trước đó",
                    "stale_failure": "báo lỗi của link cũ",
                    "after_cancellation": "tiền về sau khi đơn đã hủy",
                    "extra_payment": "trả thêm",
                    "invalid_signature": "sai chữ ký",
                    "amount_mismatch": "sai số tiền",
                    "unknown_transaction": "giao dịch lạ",
                }, "kq"), "{{kq}}")],
                "none",
                Description(
                    what="Kết quả các lần cổng thanh toán (VNPay) báo về cho hệ thống.",
                    unit="Lần mỗi giờ.",
                    read="'Tiền về sau khi đơn đã hủy' là có khoản phải hoàn tại chi nhánh.",
                    threshold="'Sai chữ ký' và 'sai số tiền' phải luôn bằng 0.",
                    source="smashcourt_payment_results_total, nhãn outcome",
                    tests="OB-BE-6",
                ),
                width=8,
                no_value="Chưa có kết quả thanh toán",
            ),
            Panel(
                "Đơn bị job hủy (1 giờ)",
                "timeseries",
                [(_vn('sum by (reason) (increase(smashcourt_booking_expirations_total{job="smashcourt-be"}[1h]))', "reason",
                     {"payment_expired": "khách không thanh toán kịp", "approval_expired": "Quản lý không duyệt kịp"}, "ly_do"), "{{ly_do}}")],
                "none",
                Description(
                    what="Số đơn hệ thống tự hủy vì hết hạn: khách không thanh toán kịp, hoặc Quản lý không duyệt kịp.",
                    unit="Đơn mỗi giờ.",
                    read="'Quản lý không duyệt kịp' khác 0 là Quản lý đang để lỡ hạn duyệt.",
                    threshold="'Quản lý không duyệt kịp' nên bằng 0.",
                    source="smashcourt_booking_expirations_total, nhãn reason",
                    tests="OB-BE-6",
                ),
                width=8,
                no_value="Chưa có đơn bị hủy do hết hạn",
            ),
        ]),
        Section("Phụ thuộc: TADSS, AI, PostgreSQL", [
            Panel(
                "BE chờ TADSS / AI (p95)",
                "timeseries",
                [(
                    'histogram_quantile(0.95, sum by (le, server_address) (rate(http_client_request_duration_seconds_bucket{job="smashcourt-be",server_address=~"tadss|ai"}[5m])))',
                    "{{server_address}}",
                )],
                "s",
                Description(
                    what="Thời gian hệ thống chờ TADSS (tính cọc) và AI (chat, gợi ý) trả lời: 95 % lần chờ ngắn hơn mức này.",
                    unit="Giây.",
                    read="AI chậm thường do phía Google.",
                    threshold="TADSS quá 0,8 giây thì hệ thống thôi chờ và thu cọc 100 %.",
                    source="http_client_request_duration_seconds_bucket, nhãn server_address",
                    tests="OB-BE-1, OB-BE-2",
                ),
                no_value="Chưa có lần gọi nào",
                width=6,
            ),
            Panel(
                "Lời gọi TADSS / AI thất bại",
                "timeseries",
                [(
                    'sum by (server_address) (rate(http_client_request_duration_seconds_count{job="smashcourt-be",server_address=~"tadss|ai",error_type!=""}[5m])) * 60',
                    "{{server_address}}",
                )],
                "reqpm",
                Description(
                    what="Số lần gọi TADSS hoặc AI bị lỗi (không kết nối được, quá giờ).",
                    unit="Lần mỗi phút.",
                    read="Khác 0 thì xem tab của dịch vụ đó cùng lúc.",
                    threshold="Lỗi kéo dài thì cần kiểm dịch vụ đó.",
                    source="http_client_request_duration_seconds_count, nhãn error_type",
                    tests="OB-BE-1",
                ),
                no_value="Không có lỗi",
                width=6,
            ),
            Panel(
                "Mạch gọi TADSS (0 đóng, 1 mở, 2 nửa mở)",
                "timeseries",
                [('max(smashcourt_tadss_circuit_state{job="smashcourt-be"})', "trạng thái")],
                "none",
                Description(
                    what="Hệ thống có đang gọi TADSS bình thường không. 0: bình thường. 1: tạm ngừng gọi vì TADSS không trả lời. 2: đang thử gọi lại.",
                    unit="0, 1 hoặc 2.",
                    read="Khác 0 thì khách vẫn đặt sân được, nhưng đơn online phải cọc 100 %.",
                    threshold="Khác 0 quá 2 phút thì gửi email.",
                    source="smashcourt_tadss_circuit_state (meter SmashCourt.Tadss)",
                    tests="BE-UT-14, BE-IT-27",
                ),
                no_value="Chưa có số liệu",
                width=6,
            ),
            Panel(
                "Kết nối PostgreSQL",
                "timeseries",
                [
                    (_vn('sum by (state) (db_client_connections_usage{job="smashcourt-be"})', "state", {"used": "đang dùng", "idle": "đang rảnh"}, "kq"), "{{kq}}"),
                    ('max(db_client_connections_max{job="smashcourt-be"})', "tối đa"),
                ],
                "short",
                Description(
                    what="Số kết nối tới cơ sở dữ liệu: đang dùng, đang rảnh và mức tối đa.",
                    unit="Kết nối.",
                    read="'Đang dùng' chạm mức tối đa thì yêu cầu phải xếp hàng, hệ thống chậm.",
                    threshold="'Đang dùng' gần mức tối đa là dấu hiệu nghẽn.",
                    source="db_client_connections_usage, db_client_connections_max",
                    tests="OB-BE-1",
                ),
                width=6,
            ),
            Panel(
                "Nhật ký gọi TADSS",
                "logs",
                [('{service_name="smashcourt-be"} |~ "TADSS (Evaluate|Override|GetDecision|ReportOutcome)|Quyết định cọc|Mạch gọi TADSS" '
                  f'!= "ReportOutcome thành công" {LOG_LINE_ONLY}', "")],
                "none",
                Description(
                    what="Từng lần hệ thống gọi TADSS và kết quả: thành công, lỗi, quá giờ.",
                    unit="Dòng, mới nhất ở trên.",
                    read="Dành cho người kỹ thuật tra lỗi. Xem nhanh đơn nào dùng chiến lược nào thì mở 'Nhật ký quyết định cọc' ở tab TADSS.",
                    threshold="Dòng lỗi ở đây cũng được đếm ở ô 'Lời gọi TADSS / AI thất bại'.",
                    source='Loki, service_name="smashcourt-be" (Integrations/Tadss/TadssClient, TadssCircuit, Services/BookingDepositService)',
                    tests="OB-BE-1",
                ),
                width=24,
            ),
        ]),
        Section("Tài nguyên", [
            *_resource_panels("smashcourt-be", "OB-BE-1", 6),
            Panel(
                "Heap .NET",
                "timeseries",
                [('sum(process_runtime_dotnet_gc_heap_size_bytes{job="smashcourt-be"})', "heap")],
                "bytes",
                Description(
                    what="Bộ nhớ chương trình đang giữ.",
                    unit="Byte.",
                    read="Tăng mãi không giảm thì nghi bị rò bộ nhớ.",
                    threshold="Chỉ theo dõi.",
                    source="process_runtime_dotnet_gc_heap_size_bytes",
                    tests="OB-BE-1",
                ),
                width=6,
                height=6,
            ),
            Panel(
                "Hàng đợi thread pool",
                "timeseries",
                [('max(process_runtime_dotnet_thread_pool_queue_length{job="smashcourt-be"})', "hàng đợi")],
                "short",
                Description(
                    what="Số việc đang xếp hàng chờ chương trình xử lý.",
                    unit="Việc.",
                    read="Thường bằng 0.",
                    threshold="Khác 0 kéo dài thì hệ thống đang chậm dần.",
                    source="process_runtime_dotnet_thread_pool_queue_length",
                    tests="OB-BE-1",
                ),
                width=6,
                height=6,
                soft_max=10,
            ),
        ]),
        _logs_section("smashcourt-be", "OB-BE-1"),
    ],
)

# ── TADSS ────────────────────────────────────────────────────────────────────

_TADSS = 'job="tadss-runtime"'
_DECISIONS = f'{_TADSS},endpoint="POST api/v3/decisions"'
_TADSS_DEFAULT = "DefaultDecisionStrategy"
_TADSS_MOCK = "MockAlternativeDecisionStrategy"
_COMPARISONS = "tadss_shadow_comparisons_total"
_NO_SHADOW = "Chưa có đơn để so"


def tadss_comparison_violations(window: str) -> str:
    """Số cặp PRIMARY / SHADOW vi phạm trong cửa sổ `window`, theo vai của Default (plan 6D-C Mục 3.7, P6-88).

    Giai đoạn shadow (chính Default) vi phạm là `lower`; giai đoạn PRIMARY (shadow Default) vi phạm là `higher` (`lower` lúc đó là bình thường: Default thấp
    hơn mức đã nâng); `status_changed` luôn là vi phạm; shadow `MockAlternative` không tính (nó cố ý bỏ qua lịch sử khách và hạ cọc giờ thấp điểm, chỉ để so); `not_comparable` (một bên fallback cọc 100 %) không tính. Counter của một bộ nhãn chỉ xuất hiện ở lần
    tăng đầu nên `increase` không thấy lần đó: cộng thêm số chuỗi mới xuất hiện trong cửa sổ (`unless ... offset`). Dùng chung cho ô dashboard và luật cảnh báo.
    """
    selectors = [
        f'{_COMPARISONS}{{{_TADSS},primary_strategy="{_TADSS_DEFAULT}",shadow_strategy!="{_TADSS_MOCK}",result="lower"}}',
        f'{_COMPARISONS}{{{_TADSS},shadow_strategy="{_TADSS_DEFAULT}",result="higher"}}',
        f'{_COMPARISONS}{{{_TADSS},shadow_strategy!="{_TADSS_MOCK}",result="status_changed"}}',
    ]
    increases = [f"(sum(increase({selector}[{window}])) or vector(0))" for selector in selectors]
    new_series = [f"(count({selector} unless {selector} offset {window}) or vector(0))" for selector in selectors]
    return " + ".join(increases + new_series)


# Mã lý do quyết định của TADSS
REASON_NAMES = {
    "TIER_DEPOSIT": "cọc theo hạng khách",
    "PEAK_HOUR_DEPOSIT": "cọc giờ cao điểm",
    "OFF_PEAK_DEPOSIT": "giảm cọc giờ thấp điểm",
    "RISK_ADJUSTED_DEPOSIT": "nâng cọc vì có tiền sử",
    "NO_SHOW_HISTORY_REVIEW": "cần duyệt: nhiều lần không đến",
    "HIGH_VALUE_REVIEW": "cần duyệt: đơn giá trị lớn",
    "REPEATED_PAYMENT_EXPIRY": "từ chối: hay giữ chỗ không trả tiền",
    "APPROVAL_WINDOW_UNAVAILABLE": "cọc 100 %: không kịp duyệt",
    "FALLBACK_STRATEGY_EXCEPTION": "cọc 100 % do sự cố",
    "FALLBACK_STRATEGY_TIMEOUT": "cọc 100 % do sự cố",
    "FALLBACK_CIRCUIT_OPEN": "cọc 100 % do sự cố",
    "OTHER": "lý do khác",
}
# Kết quả so một cặp, đọc theo chiến lược đứng cạnh Default
_VS_DEFAULT = {
    "higher": "cọc cao hơn Default",
    "equal": "bằng Default",
    "lower": "cọc thấp hơn Default",
    "status_changed": "khác kết quả Default",
    "not_comparable": "không so được",
}
# Khi Default là bên chạy thử, nhãn result ghi theo phía Default nên cao / thấp đảo lại
_VS_DEFAULT_REVERSED = {**_VS_DEFAULT, "higher": "cọc thấp hơn Default", "lower": "cọc cao hơn Default"}


def _deposit_strategy_section() -> Section:
    """Hàng "Chiến lược cọc": theo dõi song song quyết định thật và shadow (P6-88)"""
    rate_sel = f'{_TADSS},execution_type!="FALLBACK"'
    delta = "tadss_shadow_deposit_rate_delta_bucket"
    return Section("Chiến lược cọc", [
        Panel(
            "Mức cọc trung bình theo chiến lược",
            "timeseries",
            [(
                _vn(_vn(
                    f"(sum by (strategy, role) (rate(tadss_decision_deposit_rate_sum{{{rate_sel}}}[15m]))"
                    f" / sum by (strategy, role) (rate(tadss_decision_deposit_rate_count{{{rate_sel}}}[15m])))",
                    "strategy", STRATEGY_NAMES, "ten"), "role", {"PRIMARY": "thật", "SHADOW": "chạy thử"}, "vai"),
                "{{ten}} · {{vai}}",
            )],
            "percentunit",
            Description(
                what="Mức cọc trung bình mỗi chiến lược đưa ra. 'Thật' là mức khách phải trả; 'chạy thử' là mức chiến lược đó tính cho cùng đơn để so sánh, khách "
                     "không thấy.",
                unit="Phần trăm giá trị đơn.",
                read="RiskAdjusted chỉ được nâng cọc, nên đường RiskAdjusted phải nằm trên hoặc bằng Default.",
                threshold="Đường RiskAdjusted nằm dưới Default là bất thường.",
                source="tadss_decision_deposit_rate (nhãn strategy, role, execution_type)",
                tests="OB-1, OB-5",
            ),
            soft_max=1,
            no_value=_NO_SHADOW,
        ),
        Panel(
            "So song song với Default",
            "timeseries",
            [
                # Khách bình thường: Default là thật, so từng chiến lược chạy thử với Default
                (_vn(_vn(f'sum by (shadow_strategy, result) (increase({_COMPARISONS}{{{_TADSS},primary_strategy="{_TADSS_DEFAULT}"}}[15m]))',
                         "shadow_strategy", STRATEGY_NAMES, "ten"), "result", _VS_DEFAULT, "kq"),
                 "Khách bình thường · {{ten}} chạy thử: {{kq}}"),
                # Khách có tiền sử: chiến lược khác là thật, Default chạy thử; kết quả đã ghi theo phía Default nên đảo lại cho đọc theo chiến lược thật
                (_vn(_vn(f'sum by (primary_strategy, result) (increase({_COMPARISONS}{{{_TADSS},shadow_strategy="{_TADSS_DEFAULT}"}}[15m]))',
                         "primary_strategy", STRATEGY_NAMES, "ten"), "result", _VS_DEFAULT_REVERSED, "kq"),
                 "Khách có tiền sử · {{ten}} thật: {{kq}}"),
            ],
            "short",
            Description(
                what="Mỗi đơn được tính bằng cả ba chiến lược rồi so với Default: cọc cao hơn, bằng, thấp hơn, hay khác kết quả (một bên đòi duyệt, bên kia "
                     "không). Khách bình thường do Default quyết định; khách từng không đến hoặc hủy sát giờ do RiskAdjusted quyết định.",
                unit="Số đơn trong 15 phút.",
                read="RiskAdjusted chỉ nên 'cọc cao hơn Default' hoặc 'bằng Default'. MockAlternative là chiến lược đối chứng, cố ý bỏ qua lịch sử khách, nên nó 'thấp hơn' là bình "
                     "thường.",
                threshold="RiskAdjusted 'cọc thấp hơn Default' hoặc 'khác kết quả Default' thì gửi email cảnh báo.",
                source="tadss_shadow_comparisons_total (nhãn primary_strategy, shadow_strategy, result)",
                tests="OB-1, OB-5, FI-15",
            ),
            no_value=_NO_SHADOW,
        ),
        Panel(
            "Vi phạm so song song (1 giờ)",
            "stat",
            [(tadss_comparison_violations("1h"), "")],
            "short",
            Description(
                what="Số đơn trong 1 giờ mà RiskAdjusted cho cọc thấp hơn Default, hoặc cho kết quả khác Default.",
                unit="Đơn.",
                read="0 là ổn.",
                threshold="Từ 1 trở lên thì ô đỏ và có email cảnh báo.",
                source="tadss_shadow_comparisons_total",
                tests="OB-1, OB-5, FI-15",
            ),
            thresholds=[(0, "green"), (1, "red")],
            no_value="0",
        ),
        Panel(
            "Chênh lệch cọc: chạy thử trừ thật",
            "timeseries",
            [
                (_vn(_vn(f"histogram_quantile({q}, sum by (le, primary_strategy, shadow_strategy) (rate({delta}{{{_TADSS}}}[15m])))",
                         "primary_strategy", STRATEGY_NAMES, "that"), "shadow_strategy", STRATEGY_NAMES, "thu"),
                 f"{{{{that}}}} thật, {{{{thu}}}} chạy thử: {label}")
                for q, label in (("0.05", "đơn chênh ít"), ("0.5", "đơn ở giữa"), ("0.95", "đơn chênh nhiều"))
            ],
            "percentunit",
            Description(
                what="Với cùng một đơn: mức cọc chạy thử trừ mức cọc thật.",
                unit="Điểm phần trăm. Ba đường cho mỗi cặp: đơn chênh ít, đơn ở giữa, đơn chênh nhiều.",
                read="Số dương là chiến lược chạy thử đòi cọc cao hơn. Cặp 'Default thật, RiskAdjusted chạy thử' phải từ 0 trở lên; cặp 'RiskAdjusted thật, "
                     "Default chạy thử' phải từ 0 trở xuống.",
                threshold="Sai dấu như trên thì ô 'Vi phạm' sẽ đếm.",
                source="tadss_shadow_deposit_rate_delta_bucket",
                tests="OB-1, OB-5",
            ),
            no_value=_NO_SHADOW,
        ),
        Panel(
            "Quyết định theo mã lý do",
            "timeseries",
            [(f'sum by (ly_do) ({_vn(f"rate(tadss_decisions_total{{{_TADSS}}}[15m])", "reason_code", REASON_NAMES, "ly_do")}) * 60', "{{ly_do}}")],
            "short",
            Description(
                what="Số quyết định thật mỗi phút, tách theo lý do TADSS đưa ra.",
                unit="Quyết định mỗi phút.",
                read="'Nâng cọc vì có tiền sử' chỉ đến từ RiskAdjusted. 'Cọc 100 % do sự cố' nên gần như không có.",
                threshold="Không có mức cảnh báo.",
                source="tadss_decisions_total, nhãn reason_code",
                tests="OB-1, OB-5",
            ),
            no_value=TADSS_OFF,
        ),
        Panel(
            "Chạy thử: đã ghi, lỗi, bị bỏ",
            "timeseries",
            [
                (_vn(f"sum by (outcome) (rate(tadss_shadow_executions_total{{{_TADSS}}}[15m])) * 60", "outcome",
                     {"recorded": "đã ghi", "failed": "bị lỗi"}, "kq"), "{{kq}}"),
                (f"sum(rate(tadss_shadow_dropped_total{{{_TADSS}}}[15m])) * 60", "bị bỏ (hàng đợi đầy)"),
            ],
            "short",
            Description(
                what="Việc chạy thử các chiến lược phụ cho mỗi đơn: đã ghi, bị lỗi, hoặc bị bỏ vì quá đông.",
                unit="Lượt mỗi phút.",
                read="Lỗi hay bị bỏ chỉ làm thiếu số liệu để so sánh; khách không bị ảnh hưởng.",
                threshold="Không có mức cảnh báo.",
                source="tadss_shadow_executions_total, tadss_shadow_dropped_total",
                tests="OB-1, FI-15",
            ),
            no_value=_NO_SHADOW,
        ),
    ], collapsed=True)


TADSS = Dashboard(
    uid="smashcourt-van-hanh-tadss",
    title="SmashCourt Vận hành - TADSS",
    guide=(
        "1. TADSS là phần tính tiền cọc cho đơn đặt online. Rê chuột vào ⓘ cạnh tên mỗi ô để đọc giải thích.\n"
        "2. **Nhật ký quyết định cọc**: mỗi đơn một dòng (mã đơn, chiến lược, kết quả, mức cọc); Quản lý duyệt hoặc từ chối có thêm một dòng ghi tên. Xem ô này là biết đơn nào dùng chiến lược nào, ai duyệt.\n"
        "3. **Ba chiến lược tính cọc**: Default tính theo hạng khách và giờ chơi. RiskAdjusted nâng cọc cho khách từng không đến hoặc hủy sát giờ. MockAlternative là chiến lược đối chứng, chỉ chạy thử, không bao giờ áp cho khách.\n"
        "4. Khách bình thường do Default quyết định, khách có tiền sử do RiskAdjusted quyết định. Hai chiến lược còn lại vẫn tính thử trên cùng đơn để so sánh (nhóm **Chiến lược cọc**, bấm để mở); khách không thấy các mức chạy thử.\n"
        "5. **Đường lùi**: khi TADSS gặp sự cố, đơn phải cọc 100 %. Số này nên gần 0."
    ),
    sections=[
        Section(None, [
            *_kpi_identity("tadss", "tadss-runtime"),
            Panel(
                "Quyết định / phút",
                "stat",
                [(f"sum(rate(tadss_decisions_total{{{_TADSS}}}[5m])) * 60", "")],
                "short",
                Description(
                    what="Số lần TADSS tính tiền cọc mỗi phút.",
                    unit="Lần mỗi phút.",
                    read="0 là lúc không ai đặt sân online.",
                    threshold="Không có mức cảnh báo.",
                    source="tadss_decisions_total",
                    tests="OB-1",
                ),
                width=KPI_WIDTH,
                height=KPI_HEIGHT,
                sparkline=True,
                no_value="Chưa có đơn",
            ),
            Panel(
                "Đường lùi",
                "stat",
                [(
                    f"(sum(rate(tadss_fallbacks_total{{{_TADSS}}}[10m])) or vector(0)) / clamp_min(sum(rate(tadss_decisions_total{{{_TADSS}}}[10m])), 1e-9)",
                    "",
                )],
                "percentunit",
                Description(
                    what="Tỉ lệ đơn phải cọc 100 % vì TADSS gặp sự cố khi tính (lỗi hoặc quá chậm).",
                    unit="Phần trăm, trong 10 phút gần nhất.",
                    read="Gần 0 % là ổn.",
                    threshold="Vàng khi trên 5 %, đỏ khi trên 20 %. Đỏ kéo dài 10 phút thì gửi email.",
                    source="tadss_fallbacks_total / tadss_decisions_total",
                    tests="OB-1, FI-01…10",
                ),
                width=KPI_WIDTH,
                height=KPI_HEIGHT,
                thresholds=[(0, "green"), (0.05, "yellow"), (0.2, "red")],
                sparkline=True,
                no_value="Chưa có đơn",
            ),
            Panel(
                "Độ trễ p95",
                "stat",
                [(f"histogram_quantile(0.95, sum by (le) (rate(tadss_decision_duration_milliseconds_bucket{{{_DECISIONS}}}[5m])))", "")],
                "ms",
                Description(
                    what="Thời gian TADSS tính xong tiền cọc: 95 % đơn nhanh hơn mức này.",
                    unit="Mili giây (1000 là 1 giây).",
                    read="Dưới 150 là đạt mục tiêu.",
                    threshold="Trên 150 thì ô đỏ.",
                    source="tadss_decision_duration_milliseconds_bucket",
                    tests="SC1, OB-1",
                ),
                width=KPI_WIDTH,
                height=KPI_HEIGHT,
                thresholds=[(0, "green"), (150, "red")],
                sparkline=True,
                no_value="Chưa có đơn",
            ),
        ]),
        Section("Nhật ký quyết định cọc", [
            Panel(
                "Nhật ký quyết định cọc",
                "logs",
                [(f'{{service_name="smashcourt-be"}} |= "{DEPOSIT_JOURNAL_MARKER}" {LOG_LINE_ONLY}', "")],
                "none",
                Description(
                    what="Mỗi đơn đặt online một dòng: mã đơn, chiến lược đã dùng, kết quả, mức cọc. Khi Quản lý duyệt hoặc từ chối có thêm một dòng ghi tên người đó.",
                    unit="Dòng, mới nhất ở trên.",
                    read="Gõ mã đơn vào ô tìm kiếm để xem riêng một đơn. Chiến lược 'không có' là lúc TADSS tắt hoặc lỗi, đơn đó cọc 100 %.",
                    threshold="Không có mức cảnh báo.",
                    source='Loki, service_name="smashcourt-be" (Services/Deposit/DepositJournal, ghi ở BookingService và BookingApprovalService)',
                    tests="OB-BE-1",
                ),
                width=24,
                height=10,
            ),
        ]),
        Section("Quyết định", [
            Panel(
                "Quyết định theo trạng thái",
                "timeseries",
                [(_vn(f"sum by (status) (rate(tadss_decisions_total{{{_TADSS}}}[5m])) * 60", "status",
                     {"APPROVED": "duyệt tự động", "NEED_APPROVAL": "cần Quản lý duyệt", "REJECTED": "từ chối đơn"}, "kq"), "{{kq}}")],
                "short",
                Description(
                    what="Số quyết định mỗi phút theo kết quả: duyệt tự động, cần Quản lý duyệt, hoặc từ chối đơn.",
                    unit="Quyết định mỗi phút.",
                    read="'Cần Quản lý duyệt' tăng là Quản lý có thêm đơn phải xử lý.",
                    threshold="Không có mức cảnh báo.",
                    source="tadss_decisions_total, nhãn status",
                    tests="OB-1",
                ),
                no_value=TADSS_OFF,
            ),
            Panel(
                "Độ trễ p95 / p99",
                "timeseries",
                [
                    (f"histogram_quantile(0.95, sum by (le) (rate(tadss_decision_duration_milliseconds_bucket{{{_DECISIONS}}}[5m])))", "95 % đơn"),
                    (f"histogram_quantile(0.99, sum by (le) (rate(tadss_decision_duration_milliseconds_bucket{{{_DECISIONS}}}[5m])))", "99 % đơn"),
                ],
                "ms",
                Description(
                    what="Thời gian TADSS tính xong tiền cọc. Đường '95 % đơn': 95 % đơn nhanh hơn mức này; đường '99 % đơn' tương tự.",
                    unit="Mili giây (1000 là 1 giây).",
                    read="Mục tiêu: đường 95 % dưới 150, đường 99 % dưới 700.",
                    threshold="Vượt mục tiêu kéo dài là TADSS đang chậm.",
                    source="tadss_decision_duration_milliseconds_bucket",
                    tests="SC1, SC2, OB-1",
                ),
                no_value=TADSS_OFF,
            ),
            Panel(
                "Đơn chờ Manager duyệt",
                "timeseries",
                [(f"max by (branch) (tadss_pending_approvals{{{_TADSS}}})", "{{branch}}")],
                "short",
                Description(
                    what="Số đơn đang chờ Quản lý duyệt cọc, theo chi nhánh.",
                    unit="Đơn.",
                    read="Tăng mà không giảm là Quản lý chưa xử lý.",
                    threshold="Quá hạn mà chưa duyệt thì đơn tự hủy.",
                    source="tadss_pending_approvals",
                    tests="OB-1",
                ),
                no_value="Không có đơn chờ duyệt",
            ),
            Panel(
                "Quyết định gần đây",
                "logs",
                [(f'{{service_name="tadss-runtime"}} |~ "cho reservation|Approval window không khả dụng" {LOG_LINE_ONLY}', "")],
                "none",
                Description(
                    what="Ghi chép kỹ thuật của TADSS cho từng quyết định: mã quyết định, chiến lược, thời gian xử lý.",
                    unit="Dòng, mới nhất ở trên.",
                    read="Dành cho người kỹ thuật tra lỗi. Xem nhanh thì dùng 'Nhật ký quyết định cọc' ở trên.",
                    threshold="Không có mức cảnh báo.",
                    source='Loki, service_name="tadss-runtime" (TADSS.Application/Decisions/DecisionLogging)',
                    tests="OB-1",
                ),
                width=24,
            ),
        ]),
        _deposit_strategy_section(),
        Section("Chịu lỗi và cache", [
            Panel(
                "Cầu dao của từng chiến lược",
                "state-timeline",
                [(_vn(f"max by (strategy) (tadss_circuit_state{{{_TADSS}}})", "strategy", STRATEGY_NAMES, "ten"), "{{ten}}")],
                "none",
                Description(
                    what="Mỗi chiến lược có một 'cầu dao': lỗi liên tục thì TADSS tạm ngừng dùng chiến lược đó.",
                    unit="Đóng là bình thường; Mở là tạm ngừng; Nửa mở là đang thử lại.",
                    read="Mở kéo dài thì đơn của chiến lược đó phải cọc 100 %.",
                    threshold="Khác 'Đóng' là bất thường.",
                    source="tadss_circuit_state",
                    tests="FI-03, OB-1",
                ),
                mappings=[{"type": "value", "options": {
                    "0": {"text": "Đóng", "color": "green"},
                    "1": {"text": "Mở", "color": "red"},
                    "2": {"text": "Nửa mở", "color": "yellow"},
                }}],
            ),
            Panel(
                "Đường lùi theo lý do",
                "timeseries",
                [(_vn(f"sum by (reason) (rate(tadss_fallbacks_total{{{_TADSS}}}[5m])) * 60", "reason",
                     {"timeout": "quá chậm", "exception": "lỗi khi tính", "circuit_open": "cầu dao đang mở"}, "ly_do"), "{{ly_do}}")],
                "short",
                Description(
                    what="Số lần phải cọc 100 % do sự cố, tách theo nguyên nhân: quá chậm, lỗi khi tính, hoặc cầu dao đang mở.",
                    unit="Lần mỗi phút.",
                    read="Giải thích vì sao ô 'Đường lùi' tăng.",
                    threshold="Như ô 'Đường lùi'.",
                    source="tadss_fallbacks_total, nhãn reason",
                    tests="OB-1, FI-01…10",
                ),
                no_value="Không có sự cố",
            ),
            Panel(
                "Tỉ lệ cache hit",
                "timeseries",
                [(
                    f'(sum(rate(tadss_cache_requests_total{{{_TADSS},result="hit"}}[10m])) or vector(0)) / sum(rate(tadss_cache_requests_total{{{_TADSS}}}[10m]))',
                    "hit",
                )],
                "percentunit",
                Description(
                    what="Tỉ lệ kết quả lấy lại từ bộ nhớ đệm thay vì tính lại.",
                    unit="Phần trăm.",
                    read="Bộ nhớ đệm đang tắt vì mỗi đơn đều khác nhau, nên ô trống là đúng.",
                    threshold="Không có mức cảnh báo.",
                    source="tadss_cache_requests_total, nhãn result",
                    tests="OB-1",
                ),
                soft_max=1,
                no_value="Bộ nhớ đệm đang tắt (đúng thiết kế)",
            ),
        ]),
        Section("Tài nguyên", _resource_panels("tadss-runtime", "OB-1", 12)),
        _logs_section("tadss-runtime", "OB-1"),
    ],
)

# ── AI ───────────────────────────────────────────────────────────────────────

_AI = 'job="smashcourt-ai"'

AI = Dashboard(
    uid="smashcourt-van-hanh-ai",
    title="SmashCourt Vận hành - AI",
    guide=(
        "1. Tab này theo dõi phần AI (chat, gợi ý). Rê chuột vào ⓘ cạnh tên mỗi ô để đọc giải thích.\n"
        "2. Mỗi câu hỏi gửi tới AI của Google (Gemini) một lần; gần hết thời gian chờ là chờ Google trả lời.\n"
        "3. 'Bị Google giới hạn' là đã dùng hết lượt miễn phí: người dùng thấy AI tạm không trả lời được, chờ vài phút là dùng lại."
    ),
    sections=[
        Section(None, [
            *_kpi_identity("ai", "smashcourt-ai"),
            *_kpi_http(
                "smashcourt-ai", "OB-AI-1",
                [(0, "green"), (10, "yellow"), (30, "red")],
                "Vàng khi trên 10 giây, đỏ khi trên 30 giây (đã gồm thời gian chờ Google trả lời).",
            ),
        ]),
        _traffic_section("smashcourt-ai", "OB-AI-1"),
        Section("Gemini", [
            Panel(
                "Lời gọi Gemini theo kết quả",
                "timeseries",
                [(_vn(f"sum by (outcome) (rate(gemini_request_duration_seconds_count{{{_AI}}}[5m])) * 60", "outcome",
                     {"ok": "thành công", "quota": "bị Google giới hạn", "error": "lỗi khác"}, "kq"), "{{kq}}")],
                "short",
                Description(
                    what="Số lần gọi Gemini (AI của Google) mỗi phút: thành công, bị Google giới hạn, hoặc lỗi khác.",
                    unit="Lần mỗi phút.",
                    read="'Bị Google giới hạn' là đã dùng hết lượt miễn phí, chờ vài phút là dùng lại được.",
                    threshold="Bị giới hạn liên tục 10 phút thì gửi email.",
                    source="gemini_request_duration_seconds_count, nhãn outcome",
                    tests="OB-AI-1",
                ),
                no_value="Chưa có lời gọi Gemini",
            ),
            Panel(
                "Độ trễ Gemini p95",
                "timeseries",
                [(
                    _vn(f'histogram_quantile(0.95, sum by (le, gemini_operation) (rate(gemini_request_duration_seconds_bucket{{{_AI},outcome="ok"}}[15m])))',
                        "gemini_operation", {"structured": "trả dữ liệu có cấu trúc", "text": "trả văn bản"}, "kieu"),
                    "{{kieu}}",
                )],
                "s",
                Description(
                    what="Thời gian Gemini trả lời: 95 % lần gọi nhanh hơn mức này.",
                    unit="Giây.",
                    read="Vài giây là bình thường với AI. Tăng mạnh là do phía Google chậm.",
                    threshold="Không có mức cảnh báo.",
                    source="gemini_request_duration_seconds_bucket",
                    tests="OB-AI-1",
                ),
                no_value="Chưa có lời gọi Gemini",
            ),
            Panel(
                "Token 24 giờ",
                "stat",
                [(_vn(f"sum by (token_type) (increase(gemini_tokens_total{{{_AI}}}[24h]))", "token_type",
                     {"input": "gửi đi", "output": "nhận về"}, "kq"), "{{kq}}")],
                "short",
                Description(
                    what="Lượng chữ đã gửi cho Gemini và nhận về trong 24 giờ.",
                    unit="Token, đơn vị đếm chữ của AI.",
                    read="So với giới hạn mỗi ngày của Google để biết còn dùng được bao nhiêu.",
                    threshold="Không được vượt giới hạn của gói miễn phí.",
                    source="gemini_tokens_total, nhãn token_type",
                    tests="OB-AI-1",
                ),
                width=4,
                text_mode="value_and_name",
                no_value="0",
            ),
            Panel(
                "Model (24 giờ)",
                "stat",
                [(f"sum by (gemini_model) (increase(gemini_request_duration_seconds_count{{{_AI}}}[24h]))", "{{gemini_model}}")],
                "short",
                Description(
                    what="Mẫu AI của Gemini đang được dùng và số lần gọi trong 24 giờ.",
                    unit="Lần gọi.",
                    read="Đổi mẫu AI thì ô này đổi theo.",
                    threshold="Không có mức cảnh báo.",
                    source="gemini_request_duration_seconds_count, nhãn gemini_model",
                    tests="OB-AI-1",
                ),
                width=4,
                text_mode="value_and_name",
                no_value="Chưa có lời gọi",
            ),
        ]),
        Section("Tài nguyên", _resource_panels("smashcourt-ai", "OB-AI-1", 12)),
        _logs_section("smashcourt-ai", "OB-AI-1"),
    ],
)

DASHBOARDS = [BE, TADSS, AI]
