const orderForm = document.getElementById("order-form");
const customerInput = document.getElementById("customer-name");
const itemsContainer = document.getElementById("items-container");
const addItemBtn = document.getElementById("add-item-btn");
const refreshBtn = document.getElementById("refresh-btn");
const formError = document.getElementById("form-error");
const ordersBody = document.getElementById("orders-body");
const eventLog = document.getElementById("event-log");
const signalrStatus = document.getElementById("signalr-status");

let orders = [];

function addItemRow(name = "", qty = 1) {
  const row = document.createElement("div");
  row.className = "item-row";
  row.innerHTML = `
    <input type="text" class="item-name" placeholder="Tên sản phẩm" value="${escapeHtml(name)}" required>
    <input type="number" class="item-qty" min="1" value="${qty}" required>
    <button type="button" class="btn-remove" title="Xóa">X</button>
  `;
  row.querySelector(".btn-remove").addEventListener("click", () => {
    if (itemsContainer.children.length > 1) {
      row.remove();
    }
  });
  itemsContainer.appendChild(row);
}

function escapeHtml(text) {
  const div = document.createElement("div");
  div.textContent = text;
  return div.innerHTML;
}

function renderOrders() {
  if (orders.length === 0) {
    ordersBody.innerHTML = `<tr><td colspan="5" class="empty">Chưa có đơn hàng nào.</td></tr>`;
    return;
  }

  ordersBody.innerHTML = orders.map(order => {
    const itemsText = order.items
      .map(i => `${escapeHtml(i.productName)} (x${i.quantity})`)
      .join(", ");
    const createdText = new Date(order.createdAt).toLocaleString("vi-VN");
    return `
      <tr data-id="${order.id}">
        <td class="mono" title="${order.id}">${order.id.slice(0, 8)}...</td>
        <td>${escapeHtml(order.customerName)}</td>
        <td>${itemsText}</td>
        <td>${createdText}</td>
        <td><span class="status-badge status-${order.status}">${order.status}</span></td>
      </tr>
    `;
  }).join("");
}

function addLog(message) {
  const li = document.createElement("li");
  const time = new Date().toLocaleTimeString("vi-VN");
  li.textContent = `[${time}] ${message}`;
  eventLog.prepend(li);
}

async function loadOrders() {
  try {
    const res = await fetch("/orders");
    if (!res.ok) throw new Error("Không tải được danh sách đơn hàng");
    orders = await res.json();
    renderOrders();
  } catch (err) {
    ordersBody.innerHTML = `<tr><td colspan="5" class="empty">Lỗi tải dữ liệu: ${escapeHtml(err.message)}</td></tr>`;
  }
}

orderForm.addEventListener("submit", async (e) => {
  e.preventDefault();
  formError.textContent = "";

  const customerName = customerInput.value.trim();
  const items = Array.from(itemsContainer.querySelectorAll(".item-row")).map(row => ({
    productName: row.querySelector(".item-name").value.trim(),
    quantity: Number(row.querySelector(".item-qty").value)
  }));

  try {
    const res = await fetch("/orders", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ customerName, items })
    });

    const data = await res.json();
    if (!res.ok) {
      formError.textContent = data.error || "Tạo đơn hàng thất bại.";
      return;
    }

    if (!orders.some(o => o.id === data.id)) {
      orders.unshift(data);
      renderOrders();
    }
    addLog(`Tạo đơn ${data.id.slice(0, 8)}... (${data.customerName}) -> Pending`);

    customerInput.value = "";
    itemsContainer.innerHTML = "";
    addItemRow();
  } catch (err) {
    formError.textContent = "Không kết nối được tới API.";
  }
});

addItemBtn.addEventListener("click", () => addItemRow());
refreshBtn.addEventListener("click", loadOrders);

function setConnStatus(state, text) {
  signalrStatus.className = `conn-badge ${state}`;
  signalrStatus.textContent = text;
}

async function startSignalR() {
  try {
    const res = await fetch("/config");
    const cfg = await res.json();
    const hubUrl = cfg.notificationHubUrl || "http://localhost:5004/hubs/orders";

    const connection = new signalR.HubConnectionBuilder()
      .withUrl(hubUrl)
      .withAutomaticReconnect()
      .build();

    connection.on("OrderStatusChanged", (evt) => {
      const existing = orders.find(o => o.id === evt.orderId);
      if (existing) {
        existing.status = evt.status;
        renderOrders();
      } else {
        loadOrders();
      }
      addLog(`Đơn ${evt.orderId.slice(0, 8)}... cập nhật trạng thái -> ${evt.status}`);
    });

    connection.onreconnecting(() => {
      setConnStatus("reconnecting", "SignalR: Đang kết nối lại...");
      addLog("Mất kết nối SignalR, đang thử kết nối lại...");
    });

    connection.onreconnected(() => {
      setConnStatus("connected", "SignalR: Đã kết nối");
      addLog("Đã kết nối lại SignalR.");
      loadOrders();
    });

    connection.onclose(() => {
      setConnStatus("disconnected", "SignalR: Đã ngắt kết nối");
    });

    await connection.start();
    setConnStatus("connected", "SignalR: Đã kết nối");
    addLog(`Đã kết nối SignalR tới ${hubUrl}`);
  } catch (err) {
    setConnStatus("disconnected", "SignalR: Lỗi kết nối");
    addLog(`Không kết nối được SignalR: ${err.message}`);
  }
}

addItemRow("Ban phim co", 1);
loadOrders();
startSignalR();
