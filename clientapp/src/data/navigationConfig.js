/**
 * navigationConfig.js — Cấu trúc điều hướng 2 tầng & Sidebar 4 Tầng Quy trình cho MiniHTC Enterprise ERP.
 * - Topbar (#002c5f): 6 phân hệ chính giúp chuyển nhanh theo phòng ban.
 * - Sidebar trái (#ffffff): 4 Tầng Quy trình đầu–cuối rõ nét (B1→B8, Phê duyệt & Ngoại lệ, Báo cáo, Master & 650 màn hình đối chiếu).
 */
import { SCREENS_CATALOG } from './screensCatalog'

const modCount = (mod) => SCREENS_CATALOG.filter(s => s.mod === mod).length
export const PARITY_650_COUNT = SCREENS_CATALOG.filter(s => String(s.file || '').startsWith('parity/')).length

export const PROCESS_SIDEBAR_TIERS = [
  {
    id: 'tier-pipeline',
    title: '1. Luồng Nghiệp vụ Chính (từ bước 1 đến 8)',
    defaultOpen: true,
    items: [
      { to: '/', label: 'Bảng điều khiển (từ bước 1 đến 8)', icon: 'dashboard', badge: 'B1–B8' },
      { to: '/mod/warehouse?tab=tonkho', label: 'Bước 1 · Kế hoạch & Nhập khẩu xe', icon: 'warehouse' },
      { to: '/mod/sales?tab=so', label: 'Bước 2 · Đơn đặt hàng của đại lý', icon: 'order' },
      { to: '/mod/finance?tab=grt', label: 'Bước 3 · Bảo lãnh ngân hàng & tài chính', icon: 'shield' },
      { to: '/mod/warehouse?tab=mapvin', label: 'Bước 4 · Phân bổ xe & gắn số khung', icon: 'qr' },
      { to: '/mod/sales?tab=do', label: 'Bước 5 · Lệnh xuất xe & vận chuyển', icon: 'car' },
      { to: '/mod/finance?tab=vat', label: 'Bước 6 · Hóa đơn & bán lẻ', icon: 'finance' },
      { to: '/mod/service?tab=ro', label: 'Bước 7 · Xưởng dịch vụ & phụ tùng', icon: 'wrench' },
      { to: '/mod/warranty?tab=claims', label: 'Bước 8 · Bảo hành, Thu hồi lỗi & Báo cáo', icon: 'check' },
    ],
  },
  {
    id: 'tier-approvals',
    title: '2. Phê duyệt & Ngoại lệ Tài chính / Bảo hành',
    defaultOpen: true,
    items: [
      { to: '/mod/sales?tab=dc', label: 'Hợp đồng đại lý & bán lẻ', icon: 'file' },
      { to: '/mod/finance?tab=pm', label: 'Thanh toán ngân hàng', icon: 'finance' },
      { to: '/mod/finance?tab=mort', label: 'Thế chấp & giải chấp ngân hàng', icon: 'layers' },
      { to: '/screen/approvedo.html', label: 'Xác nhận Lệnh xuất xe', icon: 'check' },
      { to: '/mod/closure?tab=finance', label: 'Đối chiếu sao kê & hóa đơn chờ', icon: 'file' },
      { to: '/mod/warranty?tab=reports', label: 'Báo cáo Bảo hành Hãng', icon: 'shield' },
      { to: '/mod/warranty?tab=regdate', label: 'Tra cứu & Cập nhật Ngày ĐK Bảo hành', icon: 'check', badge: '691/691' },
      { to: '/mod/closure?tab=errws', label: 'Mã lỗi & dịch vụ đồng bộ', icon: 'settings', badge: 493 },
    ],
  },
  {
    id: 'tier-reports',
    title: '3. Trung tâm Báo cáo & Xuất Excel/PDF',
    defaultOpen: true,
    items: [
      { to: '/mod/reports?tab=all', label: 'Trung tâm báo cáo', icon: 'chart', badge: modCount('reports') },
      { to: '/mod/reports?tab=rpt284', label: 'Kho mẫu in PDF', icon: 'printer', badge: 284 },
      { to: '/mod/reports?tab=xls315', label: 'Kho mẫu Excel & PDF', icon: 'file', badge: 315 },
      { to: '/mod/reports?tab=sales', label: 'Báo cáo bán hàng · kho · tài chính', icon: 'order' },
      { to: '/mod/closure?tab=serviceprint', label: 'Báo cáo dịch vụ & mẫu in phụ tùng', icon: 'wrench' },
      { to: '/mod/closure?tab=reports', label: 'Báo cáo nhà phân phối & email tự động', icon: 'check' },
    ],
  },
  {
    id: 'tier-master',
    title: '4. Danh mục & hệ thống',
    defaultOpen: true,
    items: [
      { to: '/mod/master?tab=parity650', label: `${PARITY_650_COUNT} màn hình đối chiếu`, icon: 'layers', badge: PARITY_650_COUNT },
      { to: '/mod/master?tab=dealers', label: 'Đại lý · KV · Kho · Ngân hàng', icon: 'users' },
      { to: '/mod/master?tab=vehicles', label: 'Dòng xe · Phiên bản · Màu & 40+ DM', icon: 'car' },
      { to: '/mod/master?tab=all_masters', label: 'Bảng danh mục dùng chung', icon: 'layers', badge: modCount('master') },
      { to: '/mod/operations?tab=ops', label: 'Vận hành · Phân quyền · Nền tảng', icon: 'settings', badge: modCount('operations') + modCount('system') + modCount('baseline') },
      { to: '/mod/closure?tab=catalog', label: 'Đối chiếu dữ liệu hệ thống cũ', icon: 'check', badge: modCount('closure') },
    ],
  },
]

export const TOP_MODULES = [
  {
    id: 'overview',
    label: 'Tổng quan',
    sidebarTitle: 'Tổng quan Hệ thống',
    icon: 'dashboard',
    defaultRoute: '/',
    routes: ['/'],
    catalogMods: ['baseline'],
    groups: [
      {
        id: 'ov-core',
        title: 'Điều hành Hệ thống',
        defaultOpen: true,
        items: [
          { to: '/', label: 'Bảng điều khiển', icon: 'dashboard', badge: SCREENS_CATALOG.length },
          { to: '/mod/reports', label: 'Trung tâm Báo cáo', icon: 'chart', badge: modCount('reports') },
          { to: '/mod/closure', label: 'Đối chiếu dữ liệu hệ thống cũ', icon: 'check', badge: modCount('closure') },
        ],
      },
      {
        id: 'ov-quick',
        title: 'Truy cập nhanh Nghiệp vụ',
        defaultOpen: true,
        items: [
          { to: '/mod/sales?tab=so', label: 'Đơn đặt hàng', icon: 'order' },
          { to: '/mod/warehouse?tab=tonkho', label: 'Tồn kho phân tuổi', icon: 'warehouse' },
          { to: '/mod/finance?tab=grt', label: 'Bảo lãnh ngân hàng', icon: 'finance' },
          { to: '/mod/service?tab=ro', label: 'Lệnh sửa chữa', icon: 'wrench' },
          { to: '/mod/warranty?tab=claims', label: 'Yêu cầu Bảo hành', icon: 'shield' },
        ],
      },
      {
        id: 'ov-base',
        title: 'Màn hình nền tảng',
        defaultOpen: false,
        items: [
          { to: '/screen/approvedo.html', label: 'Xác nhận lệnh xuất xe', icon: 'file' },
          { to: '/screen/appointment.html', label: 'Lịch hẹn dịch vụ', icon: 'file' },
          { to: '/mod/operations?tab=baseline', label: `Xem ${modCount('baseline')} màn nền tảng`, icon: 'layers' },
        ],
      },
    ],
  },
  {
    id: 'sales',
    label: 'Bán hàng & Kinh doanh',
    sidebarTitle: 'Bán hàng & Kinh doanh',
    icon: 'order',
    defaultRoute: '/mod/sales',
    routes: ['/mod/sales'],
    catalogMods: ['sales'],
    groups: [
      {
        id: 'sl-core',
        title: 'Nghiệp vụ Phân phối & Bán lẻ',
        defaultOpen: true,
        items: [
          { to: '/mod/sales?tab=so', label: 'Đơn đặt hàng', icon: 'order' },
          { to: '/mod/sales?tab=dc', label: 'Hợp đồng đại lý', icon: 'file' },
          { to: '/mod/sales?tab=do', label: 'Lệnh xuất xe', icon: 'car' },
          { to: '/mod/sales?tab=deal', label: 'Giao dịch bán lẻ', icon: 'users' },
          { to: '/mod/sales?tab=screens', label: 'Danh mục màn Bán hàng', icon: 'layers', badge: modCount('sales') },
        ],
      },
      {
        id: 'sl-ext',
        title: 'Chính sách · Giá · Báo cáo',
        defaultOpen: true,
        items: [
          { to: '/mod/closure?tab=sales', label: 'Chính sách & Dự kiến 12T', icon: 'check' },
          { to: '/mod/reports?tab=sales', label: 'BC Bán hàng & Quota', icon: 'chart' },
        ],
      },
      {
        id: 'sl-screens',
        title: 'Màn hình Bán hàng mở rộng',
        defaultOpen: false,
        items: [
          { to: '/screen/salesorder.html', label: 'Đặt hàng đại lý', icon: 'file' },
          { to: '/screen/dealercontract.html', label: 'Hợp đồng đại lý', icon: 'file' },
          { to: '/screen/do.html', label: 'Lệnh xuất xe', icon: 'file' },
          { to: '/screen/dealerdeal.html', label: 'Hồ sơ giao dịch bán lẻ', icon: 'file' },
          { to: '/screen/carallocation.html', label: 'Phân bổ xe đại lý', icon: 'file' },
          { to: '/screen/discount.html', label: 'Chiết khấu & Khuyến mãi', icon: 'file' },
          { to: '/screen/dealerretailsales.html', label: 'Báo cáo bán lẻ đại lý', icon: 'file' },
          { to: '/screen/carprice.html', label: 'Bảng giá xe theo Model', icon: 'file' },
        ],
      },
    ],
  },
  {
    id: 'service',
    label: 'Dịch vụ & Bảo hành',
    sidebarTitle: 'Dịch vụ & Bảo hành',
    icon: 'wrench',
    defaultRoute: '/mod/service',
    routes: ['/mod/service', '/mod/warranty'],
    catalogMods: ['service', 'warranty'],
    groups: [
      {
        id: 'sv-workshop',
        title: 'Dịch vụ Xưởng',
        defaultOpen: true,
        items: [
          { to: '/mod/service?tab=ro', label: 'Lệnh sửa chữa', icon: 'wrench' },
          { to: '/mod/service?tab=parts', label: 'Kho phụ tùng & Đặt PT', icon: 'layers' },
          { to: '/mod/service?tab=screens', label: 'Danh mục màn Dịch vụ', icon: 'file', badge: modCount('service') },
        ],
      },
      {
        id: 'sv-warranty',
        title: 'Bảo hành & CSKH',
        defaultOpen: true,
        items: [
          { to: '/mod/warranty?tab=claims', label: 'Yêu cầu Bảo hành', icon: 'shield' },
          { to: '/mod/warranty?tab=regdate', label: 'Tra cứu & Cập nhật Ngày ĐK BH', icon: 'check' },
          { to: '/mod/warranty?tab=reports', label: 'Báo cáo Bảo hành HTC', icon: 'chart' },
          { to: '/mod/closure?tab=serviceprint', label: 'Mẫu in Dịch vụ & PT', icon: 'printer' },
          { to: '/mod/warranty?tab=screens', label: 'Danh mục màn Bảo hành', icon: 'file', badge: modCount('warranty') },
        ],
      },
      {
        id: 'sv-screens',
        title: 'Màn hình Hậu mãi mở rộng',
        defaultOpen: false,
        items: [
          { to: '/screen/appointment.html', label: 'Lịch hẹn dịch vụ', icon: 'file' },
          { to: '/screen/assignengineer.html', label: 'Gán kỹ thuật viên', icon: 'file' },
          { to: '/screen/wclaim.html', label: 'Phiếu yêu cầu bảo hành', icon: 'file' },
          { to: '/screen/war_htc_search_reg_date.html', label: 'Tra cứu Ngày ĐK Bảo hành', icon: 'file' },
          { to: '/screen/customercare.html', label: 'Chăm sóc khách hàng', icon: 'file' },
          { to: '/mod/reports?tab=service', label: 'BC Dịch vụ & Bảo hành', icon: 'chart' },
        ],
      },
    ],
  },
  {
    id: 'warehouse',
    label: 'Kho & Phụ tùng',
    sidebarTitle: 'Kho xe & Phụ tùng',
    icon: 'warehouse',
    defaultRoute: '/mod/warehouse',
    routes: ['/mod/warehouse'],
    catalogMods: ['warehouse'],
    groups: [
      {
        id: 'wh-cars',
        title: 'Kho xe & nhập khẩu',
        defaultOpen: true,
        items: [
          { to: '/mod/warehouse?tab=tonkho', label: 'Tồn kho phân tuổi', icon: 'warehouse' },
          { to: '/mod/warehouse?tab=mapvin', label: 'Gắn số khung thủ công', icon: 'qr' },
          { to: '/mod/warehouse?tab=xuatkho', label: 'Xuất nhập kho Pivot', icon: 'layers' },
          { to: '/mod/warehouse?tab=screens', label: 'Danh mục màn Kho xe', icon: 'file', badge: modCount('warehouse') },
        ],
      },
      {
        id: 'wh-parts',
        title: 'Phụ tùng · Vận tải · Báo cáo',
        defaultOpen: true,
        items: [
          { to: '/mod/service?tab=parts', label: 'Kho phụ tùng & Đặt PT', icon: 'wrench' },
          { to: '/mod/reports?tab=warehouse', label: 'Báo cáo kho & vận tải', icon: 'chart' },
        ],
      },
      {
        id: 'wh-screens',
        title: 'Màn hình Kho & Vận tải mở rộng',
        defaultOpen: false,
        items: [
          { to: '/screen/automapvin-storagerate.html', label: 'Tỷ lệ phân bổ số khung', icon: 'file' },
          { to: '/screen/transplan.html', label: 'Kế hoạch vận chuyển', icon: 'file' },
          { to: '/screen/transplan-candidates.html', label: 'VIN chờ lên kế hoạch vận tải', icon: 'file' },
          { to: '/screen/approvedo.html', label: 'Xác nhận lệnh xuất xe', icon: 'file' },
        ],
      },
    ],
  },
  {
    id: 'finance',
    label: 'Tài chính & Kế toán',
    sidebarTitle: 'Tài chính & Kế toán',
    icon: 'finance',
    defaultRoute: '/mod/finance',
    routes: ['/mod/finance'],
    catalogMods: ['finance'],
    groups: [
      {
        id: 'fn-core',
        title: 'Ngân hàng & Hóa đơn VAT',
        defaultOpen: true,
        items: [
          { to: '/mod/finance?tab=pm', label: 'Thanh toán ngân hàng', icon: 'finance' },
          { to: '/mod/finance?tab=grt', label: 'Bảo lãnh NH', icon: 'shield' },
          { to: '/mod/finance?tab=mort', label: 'Thế chấp & Giải chấp', icon: 'layers' },
          { to: '/mod/finance?tab=vat', label: 'Hóa đơn VAT HTC', icon: 'file' },
          { to: '/mod/finance?tab=screens', label: 'Danh mục màn Tài chính', icon: 'file', badge: modCount('finance') },
        ],
      },
      {
        id: 'fn-closure',
        title: 'Đối chiếu & Báo cáo Tài chính',
        defaultOpen: true,
        items: [
          { to: '/mod/closure?tab=finance', label: 'Sổ phụ · HĐ Chờ · Giải chấp', icon: 'check' },
          { to: '/mod/reports?tab=finance', label: 'BC Tài chính, BL & VAT', icon: 'chart' },
        ],
      },
      {
        id: 'fn-screens',
        title: 'Màn hình Ngân hàng mở rộng',
        defaultOpen: false,
        items: [
          { to: '/screen/bankingtrans.html', label: 'Đề nghị GD ngân hàng', icon: 'file' },
          { to: '/screen/avnpayment.html', label: 'Thanh toán phí AVN', icon: 'file' },
          { to: '/screen/bankstatement.html', label: 'Sao kê ngân hàng', icon: 'file' },
        ],
      },
    ],
  },
  {
    id: 'admin',
    label: 'Báo cáo & Quản trị',
    sidebarTitle: 'Báo cáo & Quản trị',
    icon: 'chart',
    defaultRoute: '/mod/reports',
    routes: ['/mod/reports', '/mod/master', '/mod/operations', '/mod/closure'],
    catalogMods: ['reports', 'master', 'operations', 'system', 'baseline', 'closure'],
    groups: [
      {
        id: 'ad-reports',
        title: 'Trung tâm Báo cáo',
        defaultOpen: true,
        items: [
          { to: '/mod/reports?tab=all', label: 'Tất cả Báo cáo Quản trị', icon: 'chart', badge: modCount('reports') },
          { to: '/mod/reports?tab=sales', label: 'BC Bán hàng & Quota', icon: 'order' },
          { to: '/mod/reports?tab=warehouse', label: 'BC Kho & Vận tải', icon: 'warehouse' },
          { to: '/mod/reports?tab=finance', label: 'BC Tài chính & VAT', icon: 'finance' },
          { to: '/mod/reports?tab=service', label: 'BC Dịch vụ & Bảo hành', icon: 'wrench' },
          { to: '/mod/reports?tab=rpt284', label: 'Kho 284 Mẫu In PDF', icon: 'printer', badge: 284 },
          { to: '/mod/reports?tab=xls315', label: 'Kho mẫu Excel & PDF', icon: 'file', badge: 315 },
        ],
      },
      {
        id: 'ad-master',
        title: 'Dữ liệu lõi (Master Data)',
        defaultOpen: true,
        items: [
          { to: '/mod/master?tab=dealers', label: 'Đại lý', icon: 'users' },
          { to: '/mod/master?tab=areas', label: 'Khu vực', icon: 'layers' },
          { to: '/mod/master?tab=storages', label: 'Kho xe', icon: 'warehouse' },
          { to: '/mod/master?tab=banks', label: 'Ngân hàng', icon: 'finance' },
          { to: '/mod/master?tab=vehicles', label: 'Model · Spec · Màu', icon: 'car' },
          { to: '/mod/master?tab=generic', label: 'Danh mục chung (40+)', icon: 'settings' },
          { to: '/mod/master?tab=all_masters', label: 'Tất cả Danh mục Master (180)', icon: 'layers', badge: modCount('master') },
          { to: '/mod/master?tab=screens', label: 'Danh mục màn Master', icon: 'file', badge: modCount('master') },
        ],
      },
      {
        id: 'ad-ops',
        title: 'Vận hành & Đối chiếu 100%',
        defaultOpen: false,
        items: [
          { to: '/mod/operations?tab=ops', label: 'Màn hình Vận hành', icon: 'settings', badge: modCount('operations') },
          { to: '/mod/operations?tab=baseline', label: 'Màn hình nền tảng', icon: 'layers', badge: modCount('baseline') },
          { to: '/mod/closure?tab=reports', label: 'BC TTCCK · NPP · Hồ sơ', icon: 'check' },
          { to: '/mod/closure?tab=email', label: 'Mẫu Email Tự động', icon: 'file' },
          { to: '/mod/closure?tab=errws', label: '493 Mã lỗi & 52 WebServices', icon: 'check', badge: 493 },
          { to: '/mod/closure?tab=catalog', label: 'Danh mục Đối chiếu 100%', icon: 'check', badge: modCount('closure') },
        ],
      },
    ],
  },
]

const CATALOG_MOD_TO_TOP_ID = {
  sales: 'sales',
  service: 'service',
  warranty: 'service',
  warehouse: 'warehouse',
  finance: 'finance',
  reports: 'admin',
  master: 'admin',
  operations: 'admin',
  system: 'admin',
  baseline: 'overview',
  closure: 'admin',
}

export function resolveActiveTopModule(pathname, screenMod) {
  if (pathname.startsWith('/screen/') && screenMod) {
    const topId = CATALOG_MOD_TO_TOP_ID[screenMod] || 'overview'
    return TOP_MODULES.find(m => m.id === topId) || TOP_MODULES[0]
  }
  const exact = TOP_MODULES.find(m =>
    m.routes.some(r => (r === '/' ? pathname === '/' : pathname.startsWith(r)))
  )
  return exact || TOP_MODULES[0]
}
