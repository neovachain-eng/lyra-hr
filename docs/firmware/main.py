# ESP32 MicroPython firmware for the AS608 attendance dashboard.
# Save this file to the ESP32 as main.py.
#
# Sensor wiring for a classic ESP32 / ESP32-WROOM:
#   AS608 TX  -> ESP32 GPIO16 (UART2 RX)
#   AS608 RX  -> ESP32 GPIO17 (UART2 TX)
#   AS608 GND -> ESP32 GND
#   AS608 VCC -> External supply matching the exact sensor board specification
#
# The computer communicates with this program through the ESP32 USB serial port
# using one JSON command per line. The sensor scans continuously except while
# an enrollment command is being processed.

from machine import UART, Pin
import time
import sys
import json
import os
import ubinascii
import machine

try:
    import network
    import socket
except ImportError:
    network = None
    socket = None

try:
    import select as uselect
except ImportError:
    try:
        import uselect
    except ImportError:
        uselect = None


HOST_BAUDRATE = 115200
SENSOR_UART_ID = 2
SENSOR_TX_PIN = 17
SENSOR_RX_PIN = 16
SENSOR_TARGET_BAUDRATE = 115200
WIFI_PORT = 8765
WIFI_HOST = "192.168.4.1"
WIFI_CONFIG_FILE = "nova_wifi.json"

WIFI_AP = None
WIFI_SERVER = None
WIFI_CLIENT = None
WIFI_CLIENT_BUFFER = ""
PENDING_COMMANDS = []
WATCHDOG = None
WIFI_SSID = None
WIFI_PASSWORD = None
WIFI_CREDENTIALS_PERSISTED = False
WIFI_LAST_START_MS = 0


def feed_watchdog():
    if WATCHDOG is not None:
        try:
            WATCHDOG.feed()
        except Exception:
            pass

# Onboard status LED (GPIO2 on the target ESP32 DevKit variant).
# Normal/idle state is OFF.
BOARD_LED = Pin(2, Pin.OUT)
BOARD_LED.value(0)


def led_success():
    """Known fingerprint: keep the onboard LED on for one second."""
    BOARD_LED.value(1)
    time.sleep_ms(1000)
    BOARD_LED.value(0)


def led_error():
    """Unknown fingerprint: three quick flashes."""
    for _ in range(3):
        BOARD_LED.value(1)
        time.sleep_ms(150)
        BOARD_LED.value(0)
        time.sleep_ms(150)



def emit(event, **fields):
    message = {"event": event}
    message.update(fields)
    line = json.dumps(message) + "\n"
    try:
        sys.stdout.write(line)
        sys.stdout.flush()
    except Exception:
        pass

    # Keep USB diagnostics available while delivering the same events to the
    # active TCP client. A stalled Wi-Fi client must never stop fingerprinting.
    global WIFI_CLIENT
    if WIFI_CLIENT is not None:
        try:
            WIFI_CLIENT.settimeout(0.2)
            WIFI_CLIENT.sendall(line.encode("utf-8"))
        except Exception:
            try:
                WIFI_CLIENT.close()
            except Exception:
                pass
            WIFI_CLIENT = None


def load_wifi_credentials():
    global WIFI_SSID, WIFI_PASSWORD, WIFI_CREDENTIALS_PERSISTED
    if WIFI_SSID and WIFI_PASSWORD:
        return WIFI_SSID, WIFI_PASSWORD

    try:
        with open(WIFI_CONFIG_FILE, "r") as config_file:
            config = json.load(config_file)
            ssid = config.get("ssid")
            password = config.get("password")
            if ssid and password and len(password) >= 8:
                WIFI_SSID = ssid
                WIFI_PASSWORD = password
                WIFI_CREDENTIALS_PERSISTED = True
                return WIFI_SSID, WIFI_PASSWORD
    except Exception:
        pass

    try:
        device_id = ubinascii.hexlify(machine.unique_id()).decode().upper()
    except Exception:
        device_id = "ESP32DEVICE"

    WIFI_SSID = "NOVA-" + device_id[-6:]
    try:
        WIFI_PASSWORD = ubinascii.hexlify(os.urandom(8)).decode().upper()
    except Exception:
        WIFI_PASSWORD = ("NOVA" + device_id)[-16:]

    temp_path = WIFI_CONFIG_FILE + ".tmp"
    try:
        with open(temp_path, "w") as config_file:
            json.dump({"ssid": WIFI_SSID, "password": WIFI_PASSWORD}, config_file)
            try:
                config_file.flush()
            except Exception:
                pass

        # Rename only after the complete JSON file was written.
        try:
            os.remove(WIFI_CONFIG_FILE)
        except Exception:
            pass
        os.rename(temp_path, WIFI_CONFIG_FILE)
        try:
            if hasattr(os, "sync"):
                os.sync()
        except Exception:
            pass
        WIFI_CREDENTIALS_PERSISTED = True
    except Exception as error:
        WIFI_CREDENTIALS_PERSISTED = False
        try:
            os.remove(temp_path)
        except Exception:
            pass
        emit("wifi_warning", message="رمز Wi-Fi روی فایل‌سیستم ذخیره نشد؛ برای دریافت مجدد مشخصات شبکه پس از روشن‌شدن بعدی، اتصال USB لازم خواهد بود: %s" % error)

    return WIFI_SSID, WIFI_PASSWORD

def start_wifi_access_point():
    global WIFI_AP, WIFI_SERVER, WIFI_CLIENT, WIFI_CLIENT_BUFFER, WIFI_LAST_START_MS
    WIFI_LAST_START_MS = time.ticks_ms()

    # Release partially-created sockets from a previous failed start.
    for old_socket in (WIFI_CLIENT, WIFI_SERVER):
        if old_socket is not None:
            try:
                old_socket.close()
            except Exception:
                pass
    WIFI_CLIENT = None
    WIFI_SERVER = None
    WIFI_CLIENT_BUFFER = ""

    if network is None or socket is None:
        emit("wifi_error", message="ماژول شبکه یا سوکت در این نسخه MicroPython در دسترس نیست.")
        return

    try:
        ssid, password = load_wifi_credentials()
        ap_interface = getattr(network.WLAN, "IF_AP", None)
        if ap_interface is None:
            ap_interface = network.AP_IF
        ap = network.WLAN(ap_interface)

        configured = False
        # Current MicroPython uses ssid/key/security; older releases used
        # essid/password/authmode. Keep both forms for existing ESP32 images.
        try:
            ap.config(ssid=ssid, key=password, security=3, channel=6)
            configured = True
        except Exception:
            try:
                ap.config(ssid=ssid, key=password)
                configured = True
            except Exception:
                pass

        try:
            ap.config(max_clients=1)
        except Exception:
            pass

        if not configured:
            try:
                ap.config(essid=ssid, password=password,
                          authmode=network.AUTH_WPA2_PSK, channel=6)
                configured = True
            except Exception:
                ap.config(essid=ssid, password=password)
                configured = True

        try:
            ap.config(pm=network.WLAN.PM_NONE)
        except Exception:
            pass

        ap.active(True)
        for _ in range(30):
            feed_watchdog()
            if ap.active():
                break
            time.sleep_ms(100)

        server = socket.socket()
        try:
            server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        except Exception:
            pass
        server.bind(("0.0.0.0", WIFI_PORT))
        server.listen(1)
        try:
            server.settimeout(0)
        except Exception:
            server.setblocking(False)

        WIFI_AP = ap
        WIFI_SERVER = server
        ip_address = ap.ifconfig()[0]
        emit("wifi_ready", ssid=ssid, host=ip_address, port=WIFI_PORT)
    except Exception as error:
        WIFI_AP = None
        WIFI_SERVER = None
        emit("wifi_error", message="راه‌اندازی Wi-Fi ناموفق بود: %s" % error)


def ensure_wifi_service():
    """Recover the AP/TCP listener if the radio or listener became inactive."""
    global WIFI_AP, WIFI_SERVER
    healthy = False
    try:
        healthy = (
            WIFI_AP is not None and WIFI_AP.active() and
            WIFI_SERVER is not None
        )
        if healthy and hasattr(WIFI_SERVER, "fileno"):
            healthy = WIFI_SERVER.fileno() >= 0
    except Exception:
        healthy = False

    if healthy:
        return

    if time.ticks_diff(time.ticks_ms(), WIFI_LAST_START_MS) < 5000:
        return

    start_wifi_access_point()


def accept_wifi_client():
    global WIFI_CLIENT, WIFI_CLIENT_BUFFER
    if WIFI_SERVER is None:
        return
    try:
        client, address = WIFI_SERVER.accept()
    except Exception:
        return

    try:
        client.settimeout(0)
        try:
            client.setsockopt(socket.SOL_SOCKET, socket.SO_KEEPALIVE, 1)
        except Exception:
            pass
    except Exception:
        try:
            client.setblocking(False)
        except Exception:
            pass

    if WIFI_CLIENT is not None:
        try:
            WIFI_CLIENT.close()
        except Exception:
            pass

    WIFI_CLIENT = client
    WIFI_CLIENT_BUFFER = ""
    emit("wifi_client_connected", address=address[0])


def read_wifi_commands():
    global WIFI_CLIENT, WIFI_CLIENT_BUFFER
    if WIFI_CLIENT is None:
        return []

    try:
        # Keep the fingerprint scan loop non-blocking; emit() temporarily uses
        # a short send timeout, so restore non-blocking mode before every read.
        WIFI_CLIENT.settimeout(0)
        data = WIFI_CLIENT.recv(1024)
        if not data:
            try:
                WIFI_CLIENT.close()
            except Exception:
                pass
            WIFI_CLIENT = None
            WIFI_CLIENT_BUFFER = ""
            return []

        WIFI_CLIENT_BUFFER += data.decode("utf-8")
        if len(WIFI_CLIENT_BUFFER) > 8192:
            WIFI_CLIENT_BUFFER = ""
            emit("command_error", message="بافر فرمان Wi-Fi بیش از حد بزرگ شد.")
            return []

        commands = []
        while "\n" in WIFI_CLIENT_BUFFER:
            line, WIFI_CLIENT_BUFFER = WIFI_CLIENT_BUFFER.split("\n", 1)
            line = line.strip()
            if line:
                try:
                    commands.append(json.loads(line))
                except Exception:
                    emit("command_error", message="فرمان JSON از طریق Wi-Fi نامعتبر است.")
        return commands
    except Exception:
        # Non-blocking sockets report "would block" when no complete packet
        # is available. Keep the connection alive and retry on the next loop.
        return []


class AS608Error(Exception):
    ERROR_TEXT = {
        0x01: "خطا در دریافت بسته از حسگر",
        0x02: "انگشتی روی حسگر قرار نگرفته است",
        0x03: "دریافت تصویر اثر انگشت ناموفق بود",
        0x06: "تصویر اثر انگشت کیفیت کافی ندارد",
        0x07: "نقاط ویژگی کافی در اثر انگشت پیدا نشد",
        0x08: "دو تصویر اثر انگشت با هم مطابقت ندارند",
        0x09: "اثر انگشت در حافظه پیدا نشد",
        0x0A: "ساخت الگوی اثر انگشت ناموفق بود",
        0x0B: "شناسه خارج از ظرفیت حافظه حسگر است",
        0x0C: "الگوی اثر انگشت نامعتبر است",
        0x10: "حذف اثر انگشت ناموفق بود",
        0x11: "پاک‌سازی حافظه اثر انگشت ناموفق بود",
        0x18: "خطا در نوشتن حافظه حسگر",
    }

    def __init__(self, code, operation="AS608"):
        self.code = code
        self.operation = operation
        self.message = self.ERROR_TEXT.get(code, "خطای ناشناخته حسگر")
        Exception.__init__(self, operation + ": " + self.message +
                           " (0x%02X)" % code)


class AS608:
    START_CODE = b"\xEF\x01"
    DEFAULT_ADDRESS = 0xFFFFFFFF
    DEFAULT_PASSWORD = 0x00000000
    COMMON_BAUDRATES = (57600, 115200, 38400, 19200, 9600)

    def __init__(self):
        self.address = self.DEFAULT_ADDRESS
        self.capacity = 300
        self.baudrate = 57600
        self.uart = UART(
            SENSOR_UART_ID,
            baudrate=57600,
            bits=8,
            parity=None,
            stop=1,
            tx=SENSOR_TX_PIN,
            rx=SENSOR_RX_PIN,
            rxbuf=512,
            timeout=20,
        )
        time.sleep_ms(600)

    @staticmethod
    def _u16(value):
        return bytes(((value >> 8) & 255, value & 255))

    @staticmethod
    def _u32(value):
        return bytes(((value >> 24) & 255, (value >> 16) & 255,
                      (value >> 8) & 255, value & 255))

    @staticmethod
    def _read_u16(data, index=0):
        return (data[index] << 8) | data[index + 1]

    @staticmethod
    def _read_u32(data, index=0):
        return ((data[index] << 24) | (data[index + 1] << 16) |
                (data[index + 2] << 8) | data[index + 3])

    def _flush_rx(self):
        while self.uart.any():
            self.uart.read()

    def _read_exact(self, count, deadline):
        result = bytearray()
        while len(result) < count:
            feed_watchdog()
            if time.ticks_diff(deadline, time.ticks_ms()) <= 0:
                raise OSError("پاسخی از درگاه سریال حسگر دریافت نشد.")
            available = self.uart.any()
            if available:
                chunk = self.uart.read(count - len(result))
                if chunk:
                    result.extend(chunk)
            else:
                time.sleep_ms(1)
        return bytes(result)

    def _read_packet(self, timeout_ms=1600):
        deadline = time.ticks_add(time.ticks_ms(), timeout_ms)
        previous = -1
        while True:
            current = self._read_exact(1, deadline)[0]
            if previous == 0xEF and current == 0x01:
                break
            previous = current
        header = self._read_exact(7, deadline)
        packet_address = self._read_u32(header, 0)
        packet_id = header[4]
        packet_length = self._read_u16(header, 5)
        if packet_length < 3 or packet_length > 512:
            raise ValueError("طول بسته پاسخ حسگر نامعتبر است.")
        body = self._read_exact(packet_length, deadline)
        payload = body[:-2]
        received = self._read_u16(body, len(body) - 2)
        expected = (packet_id + header[5] + header[6] + sum(payload)) & 0xFFFF
        if received != expected:
            raise ValueError("بررسی صحت بسته پاسخ حسگر ناموفق بود.")
        if packet_id != 0x07 or packet_address != self.address or not payload:
            raise ValueError("بسته پاسخ غیرمنتظره‌ای از حسگر دریافت شد.")
        return payload

    def _command(self, command, parameters=b"", timeout_ms=1600):
        payload = bytes((command,)) + bytes(parameters)
        length = len(payload) + 2
        length_bytes = self._u16(length)
        packet_id = 0x01
        checksum = (packet_id + length_bytes[0] + length_bytes[1] +
                    sum(payload)) & 0xFFFF
        packet = (self.START_CODE + self._u32(self.address) +
                  bytes((packet_id,)) + length_bytes + payload +
                  self._u16(checksum))
        self._flush_rx()
        if self.uart.write(packet) != len(packet):
            raise OSError("ارسال اطلاعات به حسگر کامل نشد.")
        response = self._read_packet(timeout_ms)
        return response[0], response[1:]

    @staticmethod
    def _check(code, operation):
        if code != 0:
            raise AS608Error(code, operation)

    def verify_password(self):
        code, _ = self._command(0x13, self._u32(self.DEFAULT_PASSWORD))
        self._check(code, "بررسی رمز حسگر")

    def read_parameters(self):
        code, data = self._command(0x0F)
        self._check(code, "خواندن تنظیمات حسگر")
        if len(data) < 16:
            raise ValueError("اطلاعات تنظیمات حسگر ناقص است.")
        capacity = self._read_u16(data, 4)
        address = self._read_u32(data, 8)
        baud_multiplier = self._read_u16(data, 14)
        if capacity:
            self.capacity = capacity
        self.address = address
        return baud_multiplier * 9600 if baud_multiplier else None

    def set_baudrate(self, baudrate):
        if baudrate < 9600 or baudrate > 115200 or baudrate % 9600:
            raise ValueError("سرعت ارتباط سریال پشتیبانی نمی‌شود.")
        multiplier = baudrate // 9600
        code, _ = self._command(0x0E, bytes((4, multiplier)))
        self._check(code, "تنظیم سرعت ارتباط حسگر")
        time.sleep_ms(150)
        self.uart.init(baudrate=baudrate, bits=8, parity=None, stop=1)
        self.baudrate = baudrate
        time.sleep_ms(60)
        self.verify_password()

    def connect(self):
        connected = False
        for baudrate in self.COMMON_BAUDRATES:
            self.uart.init(baudrate=baudrate, bits=8, parity=None, stop=1)
            self.baudrate = baudrate
            time.sleep_ms(35)
            try:
                self.verify_password()
                connected = True
                break
            except Exception:
                self._flush_rx()
        if not connected:
            raise OSError("از AS608 پاسخی دریافت نشد. تغذیه، اتصال زمین، جابه‌جایی TX/RX و سطح ولتاژ UART را بررسی کنید.")

        try:
            current = self.read_parameters()
            if current and current != SENSOR_TARGET_BAUDRATE:
                self.set_baudrate(SENSOR_TARGET_BAUDRATE)
        except Exception:
            pass
        self.verify_password()
        return self.capacity

    def capture_image(self):
        code, _ = self._command(0x01, timeout_ms=1500)
        return code

    def image_to_character(self, buffer_id):
        code, _ = self._command(0x02, bytes((buffer_id,)))
        self._check(code, "تبدیل تصویر اثر انگشت")

    def create_model(self):
        code, _ = self._command(0x05, timeout_ms=5000)
        self._check(code, "ساخت الگوی اثر انگشت")

    def store_model(self, fingerprint_id, buffer_id=1):
        code, _ = self._command(0x06, bytes((buffer_id,)) +
                                self._u16(fingerprint_id), timeout_ms=5000)
        self._check(code, "ذخیره الگوی اثر انگشت")

    def search(self, buffer_id=1):
        parameters = (bytes((buffer_id,)) + self._u16(0) +
                      self._u16(self.capacity))
        code, data = self._command(0x04, parameters, timeout_ms=5000)
        if code == 0x09:
            return None
        self._check(code, "جست‌وجو در حافظه اثر انگشت")
        if len(data) < 4:
            raise ValueError("پاسخ جست‌وجوی اثر انگشت ناقص است.")
        return self._read_u16(data, 0), self._read_u16(data, 2)

    def delete(self, fingerprint_id):
        code, _ = self._command(0x0C, self._u16(fingerprint_id) +
                                self._u16(1), timeout_ms=4000)
        self._check(code, "حذف اثر انگشت")

    def template_count(self):
        code, data = self._command(0x1D)
        self._check(code, "خواندن تعداد الگوهای ذخیره‌شده")
        if len(data) < 2:
            raise ValueError("پاسخ تعداد الگوهای ذخیره‌شده ناقص است.")
        return self._read_u16(data, 0)

    def wait_for_finger(self, stage, timeout_ms=60000):
        emit("enroll_progress", stage=stage,
             message="انگشت خود را روی حسگر قرار دهید و ثابت نگه دارید.")
        start = time.ticks_ms()
        while time.ticks_diff(time.ticks_ms(), start) < timeout_ms:
            feed_watchdog()
            service_host_control_commands(self)
            code = self.capture_image()
            if code == 0x00:
                return True
            if code not in (0x02, 0x03):
                raise AS608Error(code, "دریافت تصویر اثر انگشت")
            time.sleep_ms(70)
        raise OSError("زمان انتظار برای اثر انگشت به پایان رسید. دوباره تلاش کنید.")

    def wait_for_removal(self, stage, timeout_ms=30000):
        emit("enroll_progress", stage=stage,
             message="انگشت خود را به‌طور کامل از روی حسگر بردارید.")
        start = time.ticks_ms()
        no_finger = 0
        while time.ticks_diff(time.ticks_ms(), start) < timeout_ms:
            feed_watchdog()
            service_host_control_commands(self)
            code = self.capture_image()
            if code == 0x02:
                no_finger += 1
                if no_finger >= 2:
                    return True
            elif code == 0x00:
                no_finger = 0
            elif code != 0x03:
                raise AS608Error(code, "انتظار برای برداشتن انگشت")
            time.sleep_ms(90)
        raise OSError("زمان انتظار برای برداشتن انگشت به پایان رسید.")

    def enroll(self, fingerprint_id):
        if fingerprint_id < 0 or fingerprint_id >= self.capacity:
            raise ValueError("شناسه اثر انگشت باید بین ۰ تا %d باشد." % (self.capacity - 1))
        emit("enroll_progress", stage="first_scan", message="مرحله اول: انگشت خود را روی حسگر قرار دهید.")
        self.wait_for_finger("first_scan")
        self.image_to_character(1)
        emit("enroll_progress", stage="remove", message="تصویر اول دریافت شد. انگشت خود را بردارید.")
        self.wait_for_removal("remove")
        emit("enroll_progress", stage="second_scan", message="مرحله دوم: همان انگشت را دوباره روی حسگر قرار دهید.")
        self.wait_for_finger("second_scan")
        self.image_to_character(2)
        emit("enroll_progress", stage="matching", message="در حال مقایسه دو تصویر اثر انگشت...")
        self.create_model()
        emit("enroll_progress", stage="saving", message="در حال ذخیره الگوی اثر انگشت در حافظه حسگر...")
        self.store_model(fingerprint_id, 1)
        emit("enroll_progress", stage="remove_after_enroll",
             message="ثبت انجام شد. انگشت را بردارید تا اسکن عادی از سر گرفته شود.")
        self.wait_until_finger_removed()

    def wait_until_finger_removed(self):
        no_finger = 0
        while no_finger < 2:
            feed_watchdog()
            service_host_control_commands(self)
            try:
                code = self.capture_image()
                if code == 0x02:
                    no_finger += 1
                elif code == 0x00:
                    no_finger = 0
                elif code != 0x03:
                    time.sleep_ms(120)
            except Exception:
                time.sleep_ms(150)
            time.sleep_ms(100)


def setup_command_reader():
    if uselect is None:
        return None
    try:
        poller = uselect.poll()
        poller.register(sys.stdin, uselect.POLLIN)
        return poller
    except Exception:
        return None


COMMAND_POLLER = setup_command_reader()


def read_command():
    if COMMAND_POLLER is None:
        return None
    try:
        if not COMMAND_POLLER.poll(0):
            return None
        line = sys.stdin.readline()
        if not line:
            return None
        return json.loads(line.strip())
    except Exception:
        return None


def process_command(sensor, command, source="usb"):
    if not isinstance(command, dict):
        return
    action = command.get("cmd")
    try:
        if action == "enroll":
            fingerprint_id = int(command.get("id"))
            emit("enroll_started", id=fingerprint_id)
            sensor.enroll(fingerprint_id)
            emit("enroll_success", id=fingerprint_id,
                 template_count=sensor.template_count())
        elif action == "delete":
            fingerprint_id = int(command.get("id"))
            sensor.delete(fingerprint_id)
            emit("delete_success", id=fingerprint_id,
                 template_count=sensor.template_count())
        elif action == "heartbeat":
            emit("heartbeat_ack", channel=source)
        elif action == "wifi_info":
            if source != "usb":
                emit("command_error", message="دریافت مشخصات محرمانه Wi-Fi فقط از مسیر USB مجاز است.")
                return
            ssid, password = load_wifi_credentials()
            host = WIFI_HOST
            try:
                if WIFI_AP is not None:
                    host = WIFI_AP.ifconfig()[0]
            except Exception:
                pass
            emit("wifi_info", ssid=ssid, password=password,
                 host=host, port=WIFI_PORT,
                 persisted=WIFI_CREDENTIALS_PERSISTED)
        elif action == "ping":
            if sensor is None:
                emit("sensor_error", message="کانال ارتباطی فعال است؛ حسگر اثر انگشت هنوز آماده نیست.")
                return
            try:
                count = sensor.template_count()
            except Exception as count_error:
                count = None
                emit("sensor_warning", message="خواندن تعداد قالب‌ها ناموفق بود: %s" % count_error)
            emit("ready", capacity=sensor.capacity, baudrate=sensor.baudrate,
                 template_count=count, command_reader=(COMMAND_POLLER is not None))
        else:
            emit("command_error", message="فرمان پشتیبانی‌نشده: %s" % action)
    except Exception as error:
        if action == "enroll":
            emit("enroll_error", id=command.get("id", -1), message=str(error))
        elif action == "delete":
            emit("delete_error", id=command.get("id", -1), message=str(error))
        else:
            emit("command_error", message=str(error))


def service_host_control_commands(sensor):
    """Keep control-plane heartbeats responsive during long sensor waits."""
    ensure_wifi_service()
    command = read_command()
    if command is not None:
        action = command.get("cmd") if isinstance(command, dict) else None
        if action in ("heartbeat", "ping", "wifi_info"):
            process_command(sensor, command, source="usb")
        else:
            PENDING_COMMANDS.append((command, "usb"))

    for wifi_command in read_wifi_commands():
        action = wifi_command.get("cmd") if isinstance(wifi_command, dict) else None
        if action in ("heartbeat", "ping", "wifi_info"):
            process_command(sensor, wifi_command, source="wifi")
        else:
            PENDING_COMMANDS.append((wifi_command, "wifi"))



def reconnect_sensor(sensor):
    """Retry AS608 connection without dropping the USB/Wi-Fi control plane."""
    while True:
        for _ in range(10):
            feed_watchdog()
            accept_wifi_client()
            service_host_control_commands(None)
            time.sleep_ms(100)

        try:
            capacity = sensor.connect()
            try:
                count = sensor.template_count()
            except Exception:
                count = None
            emit("ready", capacity=capacity, baudrate=sensor.baudrate,
                 template_count=count, command_reader=(COMMAND_POLLER is not None))
            return
        except Exception as error:
            emit("sensor_error", message="اتصال مجدد حسگر ناموفق بود؛ تلاش دوباره انجام می‌شود: %s" % error)

def run():
    # Keep the access point available from startup. This removes the Wi-Fi
    # bring-up delay during USB failures and supports Wi-Fi-first deployments.
    start_wifi_access_point()
    global WATCHDOG
    try:
        # Recover automatically from a hard firmware stall. All known blocking
        # sensor and fingerprint-wait loops feed this watchdog.
        WATCHDOG = machine.WDT(timeout=8000)
    except Exception:
        WATCHDOG = None
    emit("boot", message="برنامه حضور و غیاب AS608 در حال راه‌اندازی است.")
    sensor = AS608()
    sensor_ready = False

    # Network and USB control traffic remain responsive while the fingerprint
    # sensor is unavailable and its connection is retried in the background.
    while not sensor_ready:
        feed_watchdog()
        ensure_wifi_service()
        accept_wifi_client()
        service_host_control_commands(None)
        try:
            capacity = sensor.connect()
            try:
                count = sensor.template_count()
            except Exception as count_error:
                count = None
                emit("sensor_warning", message="خواندن تعداد قالب‌ها ناموفق بود: %s" % count_error)
            emit("ready", capacity=capacity, baudrate=sensor.baudrate,
                 template_count=count, command_reader=(COMMAND_POLLER is not None))
            if COMMAND_POLLER is None:
                emit("sensor_warning", message="کانال دریافت فرمان سریال از رایانه فعال نشده است؛ نسخه MicroPython و اجرای main.py را بررسی کنید.")
            sensor_ready = True
        except Exception as error:
            emit("sensor_error", message=str(error))
            for _ in range(25):
                feed_watchdog()
                accept_wifi_client()
                service_host_control_commands(None)
                time.sleep_ms(100)

    sensor_error_streak = 0
    while True:
        feed_watchdog()
        ensure_wifi_service()
        accept_wifi_client()

        if PENDING_COMMANDS:
            pending = PENDING_COMMANDS[:]
            del PENDING_COMMANDS[:]
            for pending_command, pending_source in pending:
                process_command(sensor, pending_command, source=pending_source)

        command = read_command()
        if command is not None:
            process_command(sensor, command, source="usb")

        wifi_commands = read_wifi_commands()
        for wifi_command in wifi_commands:
            process_command(sensor, wifi_command, source="wifi")

        try:
            code = sensor.capture_image()
            if code == 0x00:
                sensor_error_streak = 0
                sensor.image_to_character(1)
                result = sensor.search(1)
                if result is None:
                    emit("unknown_fingerprint")
                    led_error()
                else:
                    fingerprint_id, confidence = result
                    emit("fingerprint", id=fingerprint_id,
                         confidence=confidence)
                    led_success()
                # Do not trigger a second attendance event while the same finger
                # remains on the reader. Resume scanning only after removal.
                sensor.wait_until_finger_removed()
            elif code in (0x02, 0x03):
                sensor_error_streak = 0
                time.sleep_ms(55)
            else:
                sensor_error_streak += 1
                emit("sensor_warning", message="کد خطا در دریافت تصویر: 0x%02X" % code)
                if sensor_error_streak >= 5:
                    emit("sensor_error", message="ارتباط حسگر ناپایدار است؛ تلاش برای اتصال مجدد...")
                    reconnect_sensor(sensor)
                    sensor_error_streak = 0
                else:
                    time.sleep_ms(250)
        except Exception as error:
            sensor_error_streak += 1
            emit("sensor_warning", message=str(error))
            if sensor_error_streak >= 5:
                emit("sensor_error", message="ارتباط حسگر قطع شده است؛ تلاش برای اتصال مجدد...")
                reconnect_sensor(sensor)
                sensor_error_streak = 0
            else:
                time.sleep_ms(350)


run()
