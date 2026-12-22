const API_BASE_URL = `${(window.timesheetApiBaseUrl || 'https://localhost:7089').replace(/\/+$/, '')}/api`;

// GLOBAL APP OBJECT (FALLBACK IF SHARED IS MISSING)
window.app = window.app || {
    loading: {
        show: function(msg) {
            let overlay = document.getElementById('app_loading_overlay');
            if (!overlay) {
                overlay = document.createElement('div');
                overlay.id = 'app_loading_overlay';
                overlay.style = "position:fixed;top:0;left:0;width:100%;height:100%;background:rgba(255,255,255,0.7);z-index:9999;display:flex;flex-direction:column;align-items:center;justify-content:center;font-family:Inter,sans-serif;";
                overlay.innerHTML = `
                    <div class="spinner-border text-brand" role="status" style="width: 3rem; height: 3rem; color:#D31145"></div>
                    <div class="mt-4 fw-boldest text-gray-800 fs-4">${msg || 'Processing...'}</div>
                `;
                document.body.appendChild(overlay);
            }
            overlay.style.display = 'flex';
        },
        hide: function() {
            const overlay = document.getElementById('app_loading_overlay');
            if (overlay) overlay.style.display = 'none';
        }
    }
};

let currentDate = new Date();
let pickerDate = new Date();
let activeView = 'monthly';

let employeeInfo = null;

const englishMonths = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
const englishDays = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
const englishDaysShort = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
const holidayMonthCache = new Map();

function formatLocalDateKey(date) {
    if (!(date instanceof Date) || Number.isNaN(date.getTime())) return '';
    const year = date.getFullYear();
    const month = String(date.getMonth() + 1).padStart(2, '0');
    const day = String(date.getDate()).padStart(2, '0');
    return `${year}-${month}-${day}`;
}

function parseLocalDateKey(dateStr) {
    const match = String(dateStr || '').trim().match(/^(\d{4})-(\d{2})-(\d{2})$/);
    if (!match) return null;
    const year = Number(match[1]);
    const month = Number(match[2]);
    const day = Number(match[3]);
    const parsed = new Date(year, month - 1, day);
    if (parsed.getFullYear() !== year || parsed.getMonth() !== month - 1 || parsed.getDate() !== day) {
        return null;
    }
    return parsed;
}

function getTodayLocalMidnight() {
    const now = new Date();
    return new Date(now.getFullYear(), now.getMonth(), now.getDate());
}

function showWeeklyRemarkModal(triggerEl) {
    const dateLabel = triggerEl?.getAttribute('data-remark-date') || '';
    const comment = triggerEl?.getAttribute('data-remark-comment') || '';
    const bodyText = comment.trim()
        ? comment.trim()
        : 'No remark from supervisor for this date.';

    if (window.Swal && typeof Swal.fire === 'function') {
        Swal.fire({
            title: dateLabel ? `Remark — ${dateLabel}` : 'Supervisor Remark',
            text: bodyText,
            icon: comment.trim() ? 'info' : undefined,
            confirmButtonText: 'Close',
            confirmButtonColor: '#D31145'
        });
    } else {
        showToast(bodyText, 'success');
    }
}

function syncTimesheetViewUrlState() {
    if (!document.getElementById('monthly_grid_container')) return;
    if (typeof window === 'undefined' || !window.location || !window.history?.replaceState) return;

    const url = new URL(window.location.href);
    url.searchParams.set('view', activeView || 'monthly');
    const dateKey = formatLocalDateKey(currentDate);
    if (dateKey) url.searchParams.set('date', dateKey);
    if (window.selectedInternId) {
        url.searchParams.set('employeeId', String(window.selectedInternId));
    }

    const nextUrl = `${url.pathname}${url.search}${url.hash}`;
    if (nextUrl !== `${window.location.pathname}${window.location.search}${window.location.hash}`) {
        window.history.replaceState(null, '', nextUrl);
    }
    window.timesheetNav?.replaceCurrent(nextUrl);
}

function applyInitialTimesheetQueryParams() {
    if (!document.getElementById('monthly_grid_container')) return;
    const params = new URLSearchParams(window.location.search);
    const parsedDate = parseLocalDateKey(params.get('date'));
    if (parsedDate) {
        currentDate = parsedDate;
    }

    const viewParam = String(params.get('view') || '').trim().toLowerCase();
    if (viewParam === 'monthly' || viewParam === 'weekly' || viewParam === 'daily') {
        activeView = viewParam;
        const buttons = Array.from(document.querySelectorAll('.timesheet-tabs-nav .nav-link'));
        const matchingBtn = buttons.find(b => b.innerText.trim().toLowerCase().includes(viewParam));
        if (matchingBtn) {
            buttons.forEach(b => b.classList.remove('active'));
            matchingBtn.classList.add('active');
        }
        document.querySelectorAll('.timesheet-view').forEach(v => v.classList.add('d-none'));
        const target = document.getElementById(`view_${viewParam}`);
        if (target) target.classList.remove('d-none');
    }
}

function escapeCalendarText(value) {
    return String(value ?? '').replace(/[&<>"']/g, character => ({
        '&': '&amp;',
        '<': '&lt;',
        '>': '&gt;',
        '"': '&quot;',
        "'": '&#39;'
    })[character]);
}

async function getHolidaysForMonth(year, month) {
    const key = `${year}-${String(month).padStart(2, '0')}`;
    if (!holidayMonthCache.has(key)) {
        holidayMonthCache.set(key, fetchAPI(`timesheet/holidays?year=${year}&month=${month}`)
            .then(result => Array.isArray(result) ? result : [])
            .catch(error => {
                holidayMonthCache.delete(key);
                throw error;
            }));
    }

    return holidayMonthCache.get(key);
}

async function getHolidaysForDates(dates) {
    const months = [...new Set(dates.map(date =>
        `${date.getFullYear()}-${date.getMonth() + 1}`))];
    const holidayLists = await Promise.all(months.map(month => {
        const [year, monthNumber] = month.split('-').map(Number);
        return getHolidaysForMonth(year, monthNumber);
    }));

    return new Map(holidayLists.flat().map(holiday => {
        const date = holiday.holidayDate || holiday.HolidayDate || '';
        const dateKey = String(date).slice(0, 10);
        return [dateKey, {
            name: holiday.holidayName || holiday.HolidayName || 'Holiday',
            description: holiday.description || holiday.Description || ''
        }];
    }));
}

function renderCalendarHoliday(holiday) {
    if (!holiday) return '';
    const description = String(holiday.description || '').trim();
    const name = escapeCalendarText(holiday.name);
    const escapedDescription = escapeCalendarText(description);
    return `<div class="calendar-holiday-note" title="${name}${description ? ` — ${escapedDescription}` : ''}">
        <span class="calendar-holiday-name"><i class="bi bi-calendar-event me-1"></i>${name}</span>
        ${description ? `<span class="calendar-holiday-description">${escapedDescription}</span>` : ''}
    </div>`;
}

function normalizeLeaveItem(leave) {
    if (!leave) return null;
    const leaveType = String(leave.leaveType || leave.LeaveType || 'Leave').trim();
    const displayLabel = String(leave.displayLabel || leave.DisplayLabel || leaveType).trim();
    const description = String(leave.description || leave.Description || '').trim();
    const status = String(leave.status || leave.Status || 'Approved').trim();
    const isHalfDay = Boolean(leave.isHalfDay ?? leave.IsHalfDay);
    const dayAmount = Number(leave.dayAmount ?? leave.DayAmount ?? 1);
    return { leaveType, displayLabel, description, status, isHalfDay, dayAmount };
}

function renderCalendarLeaves(leaves, options = {}) {
    if (!Array.isArray(leaves) || leaves.length === 0) return '';
    const compactClass = options.compact ? 'is-compact' : '';

    const itemsHtml = leaves.map(raw => {
        const leave = normalizeLeaveItem(raw);
        if (!leave) return '';

        const statusClass = leave.status.toLowerCase() === 'pending' ? 'leave-pending' : 'leave-approved';
        const halfDayClass = leave.isHalfDay ? 'leave-halfday' : '';
        const titleText = escapeCalendarText(leave.displayLabel);
        const descText = escapeCalendarText(leave.description);
        const statusTag = leave.status.toLowerCase() === 'pending'
            ? '<span class="calendar-leave-tag is-pending">Pending</span>'
            : '';
        const halfTag = leave.isHalfDay
            ? '<span class="calendar-leave-tag is-halfday">0.5d</span>'
            : '';
        const tooltipParts = [leave.displayLabel];
        if (leave.status.toLowerCase() === 'pending') tooltipParts.push('(Pending Approval)');
        if (leave.description) tooltipParts.push(`— ${leave.description}`);

        return `<div class="calendar-leave-note ${statusClass} ${halfDayClass} ${compactClass}" title="${escapeCalendarText(tooltipParts.join(' '))}">
            <div class="calendar-leave-header">
                <span class="calendar-leave-title"><i class="bi bi-calendar2-minus"></i><span>${titleText}</span></span>
                ${(halfTag || statusTag) ? `<span class="calendar-leave-tags">${halfTag}${statusTag}</span>` : ''}
            </div>
            ${descText ? `<span class="calendar-leave-desc">${descText}</span>` : ''}
        </div>`;
    }).join('');

    return itemsHtml ? `<div class="calendar-leave-list">${itemsHtml}</div>` : '';
}

function renderDailyLeaveBanner(leaves, options = {}) {
    if (!Array.isArray(leaves) || leaves.length === 0) return '';
    const allowEntryHint = options.allowEntryHint !== false;
    const normalized = leaves.map(normalizeLeaveItem).filter(Boolean);
    if (normalized.length === 0) return '';

    const hasPending = normalized.some(l => l.status.toLowerCase() === 'pending');
    const hasHalfDay = normalized.some(l => l.isHalfDay);
    const bannerClass = `${hasHalfDay ? 'has-halfday' : ''} ${!hasHalfDay && hasPending ? 'has-pending' : ''}`.trim();

    const itemsHtml = normalized.map(leave => {
        const badgeClass = leave.status.toLowerCase() === 'pending' ? 'is-pending' : 'is-approved';
        const halfBadge = leave.isHalfDay ? '<span class="calendar-leave-tag is-halfday ms-1">Half Day</span>' : '';
        const statusBadge = `<span class="calendar-leave-tag ${badgeClass} ms-1">${escapeCalendarText(leave.status)}</span>`;
        const descHtml = leave.description
            ? `<span class="text-muted fw-semibold ms-2">— ${escapeCalendarText(leave.description)}</span>`
            : '';

        return `<div class="leave-info-banner-item">
            <div>
                <span class="fw-bolder">${escapeCalendarText(leave.displayLabel)}</span>
                ${halfBadge}${statusBadge}${descHtml}
            </div>
        </div>`;
    }).join('');

    return `<div class="leave-info-banner ${bannerClass} mb-3">
        <div class="leave-info-banner-head">
            <span class="leave-info-banner-title">
                <i class="bi bi-calendar2-check text-primary"></i>
                Leave Schedule Notice
            </span>
            ${allowEntryHint ? '<span class="leave-info-banner-hint"><i class="bi bi-info-circle me-1"></i>You can still log and save timesheet entries on this leave day.</span>' : ''}
        </div>
        <div class="leave-info-banner-items">${itemsHtml}</div>
    </div>`;
}


function showToast(message, type = 'error') {
    if (window.Swal) {
        Swal.fire({
            title: type === 'error' ? 'Validation Error' : 'Success',
            text: message,
            icon: type,
            confirmButtonColor: '#D31145',
            timer: type === 'success' ? 3000 : undefined
        });
        return;
    }

    let container = document.getElementById('standard_toast_container');
    if (!container) {
        container = document.createElement('div');
        container.id = 'standard_toast_container';
        container.className = 'standard-toast-container';
        document.body.appendChild(container);
    }

    const toast = document.createElement('div');
    toast.className = `standard-toast ${type}`;
    toast.innerHTML = `
        <i class="bi bi-exclamation-circle-fill fs-4 text-brand"></i>
        <div class="toast-content">
            <span class="toast-title">${type === 'error' ? 'System Error' : 'Success'}</span>
            <span class="toast-message">${message}</span>
        </div>
    `;

    container.appendChild(toast);
    setTimeout(() => {
        toast.style.opacity = '0';
        setTimeout(() => toast.remove(), 500);
    }, 4500);
}

function switchView(viewName, btn) {
    activeView = viewName;
    document.querySelectorAll('.timesheet-tabs-nav .nav-link').forEach(b => b.classList.remove('active'));
    btn.classList.add('active');

    document.querySelectorAll('.timesheet-view').forEach(v => v.classList.add('d-none'));
    const target = document.getElementById('view_' + viewName);
    if (target) target.classList.remove('d-none');

    // UPDATE MAIN ACTION BUTTON CONTEXTUALLY
    const mainBtn = document.getElementById('main_action_btn');
    if (mainBtn) {
        // If a supervisor is viewing (has selectedInternId), we handle the button differently
        if (window.selectedInternId) {
            if (viewName === 'monthly') {
                mainBtn.classList.remove('d-none');
                mainBtn.innerHTML = '<i class="bi bi-check-circle-fill me-2"></i> Review Submission';
                mainBtn.onclick = () => handleSupervisorReview();
                mainBtn.removeAttribute('data-bs-toggle');
                mainBtn.removeAttribute('data-bs-target');
            } else {

                // Hide for weekly/daily in supervisor view
                mainBtn.classList.add('d-none');
            }
        } else {
            // EMPLOYEE VIEW LOGIC
            if (viewName === 'weekly') {
                mainBtn.classList.add('d-none');
            } else if (viewName === 'daily') {
                mainBtn.classList.remove('d-none');
                mainBtn.innerHTML = '<i class="bi bi-pencil-square"></i> Edit Timesheet';
                mainBtn.removeAttribute('data-bs-toggle');
                mainBtn.removeAttribute('data-bs-target');
                mainBtn.onclick = () => window.location.href = '/Timesheet/Employee/Entry';
            } else {
                // Interns no longer submit their timesheet manually
                mainBtn.classList.add('d-none');
            }
        }
    }

    const editBtn = document.getElementById('btn_edit_timesheet');
    if (editBtn) {
        if (viewName === 'daily' && !window.selectedInternId) {
            editBtn.classList.remove('d-none');
            const dateStr = formatLocalDateKey(currentDate);
            editBtn.onclick = () => window.location.href = `/Timesheet/Employee/Entry?date=${dateStr}`;
        } else {
            editBtn.classList.add('d-none');
        }
    }

    const viewTsBtn = document.getElementById('btn_view_timesheet');
    if (viewTsBtn) {
        if (viewName === 'monthly' && !window.selectedInternId) {
            viewTsBtn.classList.remove('d-none');
            viewTsBtn.onclick = () => window.location.href = `/Timesheet/Employee/ReportDetail?year=${currentDate.getFullYear()}&month=${currentDate.getMonth() + 1}`;
        } else {
            viewTsBtn.classList.add('d-none');
        }
    }

    const projFilter = document.getElementById('supervisor_daily_project_filter');
    if (projFilter) {
        if (viewName === 'daily' && window.selectedInternId) {
            projFilter.classList.remove('d-none');
        } else {
            projFilter.classList.add('d-none');
            projFilter.value = '';
        }
    }

    syncTimesheetViewUrlState();
    renderCurrentState();
}

function handleSupervisorReview() {
    if (!window.dashboardData || !window.dashboardData.submissionStatus) {
        showToast('Submission data not loaded yet.', 'error');
        return;
    }

    const status = window.dashboardData.submissionStatus;
    const submissionId = window.dashboardData.submissionId;

    if (status === 'Not Submitted') {
        Swal.fire({
            title: 'Not Submitted',
            text: 'This intern has not submitted their timesheet for this month yet. You cannot review it at this stage.',
            icon: 'warning',
            confirmButtonColor: '#D31145',
            confirmButtonText: 'Confirm'
        });
    } else {
        window.location.href = `/Timesheet/Supervisor/Review?id=${submissionId}`;
    }
}


function jumpToDaily(dateStr) {
    currentDate = parseLocalDateKey(dateStr) || new Date(dateStr);
    const dailyBtn = Array.from(document.querySelectorAll('.timesheet-tabs-nav button')).find(b => b.innerText.toLowerCase().includes('daily'));
    if (dailyBtn) {
        switchView('daily', dailyBtn);
    } else {
        // Fallback if triggered from a page without tabs (like Entry)
        window.location.href = `/Timesheet/Employee/Management?view=daily&date=${dateStr}`;
    }
}

function renderCurrentState() {
    updateDateLabel();
    syncTimesheetViewUrlState();

    const editBtn = document.getElementById('btn_edit_timesheet');
    if (editBtn) {
        if (activeView === 'daily' && !window.selectedInternId) {
            editBtn.classList.remove('d-none');
            const dateStr = formatLocalDateKey(currentDate);
            editBtn.onclick = () => window.location.href = `/Timesheet/Employee/Entry?date=${dateStr}`;
        } else {
            editBtn.classList.add('d-none');
        }
    }

    const viewTsBtn = document.getElementById('btn_view_timesheet');
    if (viewTsBtn) {
        if (activeView === 'monthly' && !window.selectedInternId) {
            viewTsBtn.classList.remove('d-none');
            viewTsBtn.onclick = () => window.location.href = `/Timesheet/Employee/ReportDetail?year=${currentDate.getFullYear()}&month=${currentDate.getMonth() + 1}`;
        } else {
            viewTsBtn.classList.add('d-none');
        }
    }
    
    // SYNC MAIN ACTION BUTTON FOR SUPERVISOR
    const mainBtn = document.getElementById('main_action_btn');
    if (mainBtn && window.selectedInternId) {
        if (activeView === 'monthly') {
            mainBtn.classList.remove('d-none');
            mainBtn.innerHTML = '<i class="bi bi-check-circle-fill me-2"></i> Review Submission';
            mainBtn.onclick = () => handleSupervisorReview();
        } else {
            mainBtn.classList.add('d-none');
        }
    }

    if (activeView === 'monthly') renderMonthlyGrid();
    if (activeView === 'weekly') renderWeeklyGrid();
    if (activeView === 'daily') renderDailyGrid();
}


function updateDateLabel(direction = 'right') {
    const label = document.getElementById('current_view_label');
    if (!label) return;

    // Apply animation
    label.classList.remove('slide-in-right', 'slide-in-left');
    void label.offsetWidth; // Trigger reflow
    label.classList.add(direction === 'right' ? 'slide-in-right' : 'slide-in-left');

    if (activeView === 'monthly') {
        label.innerText = `${englishMonths[currentDate.getMonth()]} ${currentDate.getFullYear()}`;
    } else if (activeView === 'weekly') {
        // Snap currentDate to Monday
        const day = currentDate.getDay();
        const diff = currentDate.getDate() - day + (day === 0 ? -6 : 1);
        currentDate.setDate(diff);

        const start = new Date(currentDate);
        const end = new Date(currentDate);
        end.setDate(start.getDate() + 6);
        label.innerText = `${start.getDate()} ${englishMonths[start.getMonth()].substr(0, 3)} - ${end.getDate()} ${englishMonths[end.getMonth()].substr(0, 3)} ${end.getFullYear()}`;
    } else {
        label.innerText = `${englishMonths[currentDate.getMonth()]} ${currentDate.getDate()}, ${currentDate.getFullYear()}`;
    }
}

function getStatusPillClass(status) {
    const normalized = String(status || '').trim();
    if (normalized === 'Approved') {
        return { cls: 'badge-pill-approved', label: 'Approved' };
    }
    if (normalized === 'Need Revision' || normalized === 'Needs Revision' || normalized === 'Revision') {
        return { cls: 'badge-pill-revision', label: 'Needs Revision' };
    }
    if (normalized === 'Waiting for Approval' || normalized === 'Needs Approval' || normalized === 'Waiting' || normalized === 'Pending') {
        return { cls: 'badge-pill-needs-approval', label: 'Needs Approval' };
    }
    return { cls: 'badge-pill-draft', label: normalized || 'Draft' };
}

function renderStatusBadgePill(status, extraAttributes = '') {
    const { cls, label } = getStatusPillClass(status);
    const attrs = extraAttributes ? ` ${extraAttributes.trim()}` : '';
    return `<span class="badge-pill-status ${cls}"${attrs}>${escapeCalendarText(label)}</span>`;
}

function updateHeaderStatusBadge(status) {
    const badge = document.getElementById('header_status_badge');
    if (!badge) return;
    if (!status || status === 'Not Submitted') {
        badge.classList.add('d-none');
        badge.innerHTML = '';
        return;
    }
    badge.classList.remove('d-none');
    badge.innerHTML = renderStatusBadgePill(status, 'style="padding: 8px 18px !important; font-size: 0.85rem !important;"');
}

function moveDate(offset, direction = 'right') {
    if (activeView === 'monthly') currentDate.setMonth(currentDate.getMonth() + offset);
    else if (activeView === 'weekly') currentDate.setDate(currentDate.getDate() + (offset * 7));
    else currentDate.setDate(currentDate.getDate() + offset);
    
    updateDateLabel(direction);
    syncTimesheetViewUrlState();

    const editBtn = document.getElementById('btn_edit_timesheet');
    if (editBtn && activeView === 'daily' && !window.selectedInternId) {
        const dateStr = formatLocalDateKey(currentDate);
        editBtn.onclick = () => window.location.href = `/Timesheet/Employee/Entry?date=${dateStr}`;
    }
    
    if (activeView === 'monthly') renderMonthlyGrid();
    if (activeView === 'weekly') renderWeeklyGrid();
    if (activeView === 'daily') renderDailyGrid();
}

function getMonthlyDayBadgeHtml(submissionStatus, dayRemark, calendarBadgeStyle) {
    const remark = String(dayRemark || '').trim();
    if (submissionStatus === 'Approved' || remark === '[APPROVED]') {
        return `<span class="badge-pill-status badge-pill-approved" ${calendarBadgeStyle}>Approved</span>`;
    }
    if (remark && remark !== '[APPROVED]') {
        return `<span class="badge-pill-status badge-pill-revision" ${calendarBadgeStyle}>Needs Revision</span>`;
    }
    return `<span class="badge-pill-status badge-pill-needs-approval" ${calendarBadgeStyle}>Needs Approval</span>`;
}

async function renderMonthlyGrid() {
    const container = document.getElementById('monthly_grid_container');
    if (!container) return;
    container.innerHTML = `<div class="w-100 text-center p-10">Fetching ${englishMonths[currentDate.getMonth()]} data...</div>`;

    const y = currentDate.getFullYear(), m = currentDate.getMonth();
    const targetParam = window.selectedInternId ? `&targetEmployeeId=${window.selectedInternId}` : '';
    const [data, holidaysByDate] = await Promise.all([
        fetchAPI(`timesheet/monthly?year=${y}&month=${m + 1}${targetParam}`),
        getHolidaysForMonth(y, m + 1).then(holidays => new Map(holidays.map(holiday => {
            const date = holiday.holidayDate || holiday.HolidayDate || '';
            return [String(date).slice(0, 10), {
                name: holiday.holidayName || holiday.HolidayName || 'Holiday',
                description: holiday.description || holiday.Description || ''
            }];
        })))
    ]);

    container.innerHTML = "";
    const firstDay = new Date(y, m, 1).getDay();
    const totalDays = new Date(y, m + 1, 0).getDate();
    const offset = (firstDay === 0) ? 6 : firstDay - 1;

    for (let i = 0; i < offset; i++) container.innerHTML += '<div class="grid-cell outside"><span class="cell-date-num">-</span></div>';

    const submissionStatus = data?.submissionStatus || 'Not Submitted';
    updateHeaderStatusBadge(null); // Do not show header status in monthly view
    const calendarBadgeStyle = 'style="padding: 4px 10px !important; font-size: 0.65rem !important; min-width: auto !important; width: fit-content;"';

    for (let d = 1; d <= totalDays; d++) {
        const dObj = new Date(y, m, d);
        const isToday = (dObj.toDateString() === new Date().toDateString());
        const isWeekend = (dObj.getDay() === 0 || dObj.getDay() === 6);
        const dateParam = `${y}-${(m + 1).toString().padStart(2, '0')}-${d.toString().padStart(2, '0')}`;

        // Find data for this specific day from API result
        const dayData = data?.days?.find(day => {
            const rawDate = String(day.date || day.Date || '').slice(0, 10);
            if (rawDate === dateParam) return true;
            const dDate = parseLocalDateKey(rawDate);
            return Boolean(dDate) && dDate.getFullYear() === y && dDate.getMonth() === m && dDate.getDate() === d;
        });
        const holiday = holidaysByDate.get(dateParam);
        const dayLeaves = dayData?.leaves || dayData?.Leaves || [];
        const hasWork = dayData && dayData.totalMinutes > 0;
        
        const dayRemark = (dayData?.supervisorRemark || dayData?.SupervisorRemark || '').trim();
        let dayBadgeHtml = '';
        if (hasWork) {
            dayBadgeHtml = getMonthlyDayBadgeHtml(submissionStatus, dayRemark, calendarBadgeStyle);
        }
        
        let workSummary = '';
        if (dayData && dayData.remark) {
            if (dayData.remark === 'HOLIDAY' && holiday) {
                workSummary = '';
            } else if (dayData.remark === 'HOLIDAY') {
                workSummary = `<div style="background: #D31145; border-radius: 6px; padding: 6px 10px; margin-top: 10px;">
                    <span style="color: white; font-weight: 700; font-size: 0.75rem;">Holiday</span>
                </div>`;
            } else if (dayData.remark === 'PERSONAL LEAVE') {
                workSummary = `<div style="background: #8A97A8; border-radius: 6px; padding: 6px 10px; margin-top: 10px;">
                    <span style="color: white; font-weight: 700; font-size: 0.75rem;">Personal Leave</span>
                </div>`;
            } else if (dayData.remark === 'OFF') {
                workSummary = `<div style="background: #8A97A8; border-radius: 6px; padding: 6px 10px; margin-top: 10px;">
                    <span style="color: white; font-weight: 700; font-size: 0.75rem;">OFF</span>
                </div>`;
            }
        } else if (hasWork && dayData.projectMinutes) {
            const projectEntries = Object.entries(dayData.projectMinutes);
            const extraCount = projectEntries.length - 2;
            let extraHtml = '';
            if (extraCount > 0) {
                const popoverContent = projectEntries.slice(2).map(([p, m]) => `<div class="d-flex justify-content-between mb-1" style="font-size: 0.75rem;"><span class="fw-bold me-4">${p}</span><span class="text-muted">${(m/60).toFixed(1)} hrs</span></div>`).join('');
                extraHtml = `<div class="work-more-label text-center" 
                                  data-bs-toggle="popover" 
                                  data-bs-trigger="hover focus" 
                                  data-bs-placement="right" 
                                  data-bs-html="true"
                                  title="Other Projects"
                                  data-bs-content='${popoverContent.replace(/'/g, "&apos;")}'
                                  onclick="event.stopPropagation();"
                                  style="background: #EAEAEA; border-radius: 6px; padding: 2px 0; font-size: 0.65rem; color: #7A7A7A; font-weight: 700; cursor: pointer; width: 100%; margin-top: 2px; transition: background 0.2s;"
                                  onmouseover="this.style.background='#DCDCDC'" onmouseout="this.style.background='#EAEAEA'">
                                +${extraCount} More
                             </div>`;
            }

            workSummary = `<div class="cell-work-summary">
                ${projectEntries.slice(0, 2).map(([pName, mins]) => `
                    <div class="work-item-small" style="background: #F4F5F7; border: none; border-radius: 8px; padding: 4px 8px; margin-bottom: 3px;">
                        <span class="work-pname text-truncate" style="font-weight: 600; font-size: 0.7rem; color: #4A4A4A; display: inline-block; max-width: 65%;">${pName || 'Unknown'}</span>
                        <span class="work-pdur ms-auto float-end" style="font-weight: 600; font-size: 0.7rem; color: #8A8A8A;">${(mins/60).toFixed(1)} hrs</span>
                    </div>
                `).join('')}
                ${extraHtml}
            </div>`;
        }

        const todayMidnight = getTodayLocalMidnight();
        const isFutureDay = !window.selectedInternId && dObj > todayMidnight;
        const employeeEntryUrl = `/Timesheet/Employee/Entry?date=${dateParam}`;
        const clickAction = isFutureDay
            ? ''
            : (window.selectedInternId || hasWork
                ? `jumpToDaily('${dateParam}')`
                : `window.location.href='${employeeEntryUrl}'`);
        const cellStyle = isFutureDay
            ? 'position: relative; cursor: not-allowed; padding: 12px; min-height: 160px; height: auto; border-right: 1px solid #E1E3EA; border-bottom: 1px solid #E1E3EA; background: #F9FAFB; opacity: 0.55;'
            : 'position: relative; cursor: pointer; padding: 12px; min-height: 160px; height: auto; border-right: 1px solid #E1E3EA; border-bottom: 1px solid #E1E3EA;';
        const clickAttr = clickAction ? `onclick="${clickAction}"` : 'title="Future dates cannot be logged"';
        container.innerHTML += `
            <div class="grid-cell ${isToday ? 'is-today' : ''} ${hasWork ? 'has-data' : ''} ${isFutureDay ? 'is-future-disabled' : ''}" 
                 ${clickAttr}
                 style="${cellStyle}">
                <div class="d-flex justify-content-between align-items-start mb-2">
                    <span class="cell-date-num ${isWeekend && !isToday ? 'text-danger' : ''}" style="${isToday ? 'background: #3F4254; color: white; width: 28px; height: 28px; border-radius: 50%; display: flex; align-items: center; justify-content: center; font-size: 0.9rem;' : 'font-size: 0.95rem; font-weight: 700;'}">${d}</span>
                    ${dayBadgeHtml}
                </div>
                ${renderCalendarHoliday(holiday)}
                ${renderCalendarLeaves(dayLeaves)}
                ${workSummary}
            </div>`;
    }

    // Initialize Bootstrap Popovers
    if (typeof bootstrap !== 'undefined' && bootstrap.Popover) {
        const popoverTriggerList = [].slice.call(container.querySelectorAll('[data-bs-toggle="popover"]'));
        popoverTriggerList.map(function (popoverTriggerEl) {
            return new bootstrap.Popover(popoverTriggerEl, { 
                container: 'body',
                template: '<div class="popover shadow-sm border-0" role="tooltip"><div class="popover-arrow"></div><h3 class="popover-header bg-white border-bottom fw-bold" style="font-size: 0.8rem; padding: 8px 12px; color: #3F4254;"></h3><div class="popover-body" style="padding: 8px 12px;"></div></div>'
            });
        });
}
}

async function renderWeeklyGrid() {
    const headerRow = document.getElementById('weekly_header_row');
    const tableBody = document.querySelector('.weekly-master-table tbody');
    if (!tableBody) return;

    // Loading State
    tableBody.innerHTML = '<tr><td colspan="9" class="text-center p-10"><div class="spinner-border text-danger" role="status"></div></td></tr>';

    const dateStr = formatLocalDateKey(currentDate);
    const targetParam = window.selectedInternId ? `&targetEmployeeId=${window.selectedInternId}` : '';
    const weekDates = Array.from({ length: 7 }, (_, index) => {
        const date = new Date(currentDate);
        date.setDate(currentDate.getDate() + index);
        return date;
    });
    const [data, holidaysByDate] = await Promise.all([
        fetchAPI(`timesheet/weekly?weekStartDate=${dateStr}${targetParam}`),
        getHolidaysForDates(weekDates)
    ]);

    updateHeaderStatusBadge(data?.submissionStatus);

    if (!data || !data.days || data.days.length === 0) {
        tableBody.innerHTML = '<tr><td colspan="9" class="text-center p-10 text-muted">No data found for this week.</td></tr>';
        return;
    }

    tableBody.innerHTML = data.days.map((day, i) => {
        const d = new Date(currentDate);
        d.setDate(currentDate.getDate() + i);
        const dKey = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
        const holidayNotice = renderCalendarHoliday(holidaysByDate.get(dKey));
        const leaveNotice = renderCalendarLeaves(day.leaves || day.Leaves, { compact: true });
        
        const isWeekend = (d.getDay() === 0 || d.getDay() === 6);
        const hasActualRemark = day.hasComment === true || (day.remark && day.remark !== '' && day.remark !== 'OFF' && day.remark !== 'HOLIDAY' && day.remark !== 'PERSONAL LEAVE');
        
        let bgClass = '';
        if (hasActualRemark) {
            bgClass = 'bg-light';
        }
        
        // Status badge
        let statusBadge = '';
        if (day.status) {
            statusBadge = renderStatusBadgePill(day.status);
        }

        // Projects
        const projectsHtml = day.projects && day.projects.length > 0 ? day.projects.join('<br>') : (day.remark === 'OFF' || day.remark === 'HOLIDAY' || day.remark === 'PERSONAL LEAVE' ? `<span class="text-gray-500 fw-bolder" style="letter-spacing: 0.5px">${day.remark}</span>` : '-');
        const appsHtml = day.appsUsed && day.appsUsed.length > 0 ? day.appsUsed.join('<br>') : '-';
        const tasksHtml = day.tasks && day.tasks.length > 0 ? day.tasks.join('<br>') : (day.remark === 'OFF' || day.remark === 'HOLIDAY' || day.remark === 'PERSONAL LEAVE' ? `<span class="text-gray-500 fw-bolder" style="letter-spacing: 0.5px">${day.remark}</span>` : '-');
        const locationsHtml = day.locations && day.locations.length > 0 ? day.locations.join('<br>') : (day.remark === 'OFF' || day.remark === 'HOLIDAY' || day.remark === 'PERSONAL LEAVE' ? `<span class="text-gray-500 fw-bolder" style="letter-spacing: 0.5px">${day.remark}</span>` : '-');

        // Remark Icon Logic
        let remarkHtml = '';
        if (day.remark === 'OFF' || day.remark === 'HOLIDAY' || day.remark === 'PERSONAL LEAVE') {
            remarkHtml = `<span class="text-gray-500 fw-boldest" style="font-size: 0.8rem; letter-spacing: 1px;">${day.remark}</span>`;
        } else {
            const iconColor = hasActualRemark ? '#D31145' : '#B5B5C3';
            const iconClass = hasActualRemark ? 'bi-chat-left-text-fill' : 'bi-chat-left-text';
            const safeComment = escapeCalendarText(day.supervisorComment || day.SupervisorComment || '');
            const safeDateLabel = escapeCalendarText(`${day.dayOfWeek}, ${day.date}`);
            remarkHtml = `<i class="bi ${iconClass}" style="color: ${iconColor}; font-size: 1.25rem; cursor: pointer; padding: 4px; transition: color 0.2s;" data-remark-date="${safeDateLabel}" data-remark-comment="${safeComment}" onclick="event.stopPropagation(); showWeeklyRemarkModal(this);"></i>`;
        }
        
        const isFutureDay = !window.selectedInternId && new Date(d.getFullYear(), d.getMonth(), d.getDate()) > getTodayLocalMidnight();

        // Handle Empty State Row
        if (day.totalMinutes === 0 && !hasActualRemark && day.remark !== 'OFF' && day.remark !== 'HOLIDAY' && day.remark !== 'PERSONAL LEAVE') {
            if (isFutureDay) {
                return `
                <tr class="align-middle" style="border-bottom: 1px solid #F1F4F9; background: #F9FAFB; opacity: 0.6; cursor: not-allowed;" title="Future dates cannot be logged">
                    <td class="text-center py-5">${statusBadge}</td>
                    <td class="py-5"><span class="text-muted fw-bold">${day.dayOfWeek}</span></td>
                    <td class="py-5"><span class="text-muted fw-bold">${day.date}</span></td>
                    <td colspan="6" class="text-center py-5">
                        ${holidayNotice}
                        ${leaveNotice}
                        <span class="text-muted fw-semibold" style="font-style: italic;">Upcoming date</span>
                    </td>
                </tr>`;
            }
            return `
            <tr class="align-middle" style="border-bottom: 1px solid #F1F4F9; cursor: pointer; transition: all 0.2s;" onmouseover="this.style.backgroundColor='#FDFDFD'" onmouseout="this.style.backgroundColor='transparent'" onclick="jumpToDaily('${dKey}')">
                <td class="text-center py-5">${statusBadge}</td>
                <td class="py-5"><span class="text-dark fw-bold">${day.dayOfWeek}</span></td>
                <td class="py-5"><span class="text-gray-600 fw-bold">${day.date}</span></td>
                <td colspan="6" class="text-center py-5">
                    ${holidayNotice}
                    ${leaveNotice}
                    <span class="text-muted fw-bold d-inline-flex align-items-center justify-content-center" style="font-style: italic; background: #F9F9F9; padding: 8px 18px; border-radius: 50px; border: 1px dashed #E1E3EA; transition: all 0.2s;" onmouseover="this.style.background='#F1F3F8'; this.style.color='#181C32'" onmouseout="this.style.background='#F9F9F9'; this.style.color='#6C757D'">
                        <i class="bi bi-plus-circle me-2"></i>No entry. Click to fill timesheet
                    </span>
                </td>
            </tr>`;
        }

        return `
        <tr class="align-middle ${bgClass}" style="border-bottom: 1px solid #F1F4F9; cursor: pointer; transition: background-color 0.2s;" onmouseover="this.style.backgroundColor='#FDFDFD'" onmouseout="this.style.backgroundColor='transparent'" onclick="jumpToDaily('${dKey}')">
            <td class="text-center py-5">${statusBadge}</td>
            <td class="py-5"><span class="text-dark fw-bold">${day.dayOfWeek}</span></td>
            <td class="py-5"><span class="text-gray-600 fw-bold">${day.date}</span></td>
            <td class="text-center py-5"><span class="fs-6 text-dark fw-bolder">${day.totalFormatted}</span></td>
            <td class="text-start py-5"><span class="text-dark fw-bold d-block" style="line-height: 1.6;">${projectsHtml}</span></td>
            <td class="text-start py-5"><span class="text-dark fw-bold d-block" style="line-height: 1.6;">${appsHtml}</span></td>
            <td class="text-start py-5"><span class="text-dark fw-bold d-block" style="line-height: 1.6; max-width: 250px;">${tasksHtml}</span></td>
            <td class="text-start py-5"><span class="text-dark fw-bold d-block" style="line-height: 1.6;">${locationsHtml}</span></td>
            <td class="text-center py-5">${holidayNotice}${leaveNotice}${remarkHtml}</td>
        </tr>`;
    }).join('');
}

async function renderDailyGrid() {
    const tableBody = document.getElementById('view_daily_tbody');
    if (!tableBody) return;

    const thead = tableBody.closest('table').querySelector('thead');

    // UI header reset
    if (thead) {
        thead.style.display = '';
    }

    const dateStr = formatLocalDateKey(currentDate);
    const targetParam = window.selectedInternId ? `&targetEmployeeId=${window.selectedInternId}` : '';
    const [data, holidayList] = await Promise.all([
        fetchAPI(`timesheet/daily?date=${dateStr}${targetParam}`),
        getHolidaysForMonth(currentDate.getFullYear(), currentDate.getMonth() + 1)
    ]);
    const holiday = holidayList.find(item =>
        String(item.holidayDate || item.HolidayDate || '').slice(0, 10) === dateStr);
    const holidayNotice = renderCalendarHoliday(holiday ? {
        name: holiday.holidayName || holiday.HolidayName || 'Holiday',
        description: holiday.description || holiday.Description || ''
    } : null);
    const leaveBanner = renderDailyLeaveBanner(data?.leaves || data?.Leaves, {
        allowEntryHint: !window.selectedInternId
    });

    updateHeaderStatusBadge(data?.submissionStatus);

    const isFutureDay = !window.selectedInternId
        && new Date(currentDate.getFullYear(), currentDate.getMonth(), currentDate.getDate()) > getTodayLocalMidnight();

    const editBtn = document.getElementById('btn_edit_timesheet');
    if (editBtn) {
        if ((data && data.submissionStatus === 'Approved') || isFutureDay) {
            editBtn.classList.add('disabled');
            editBtn.style.opacity = '0.5';
            editBtn.style.pointerEvents = 'none';
            editBtn.title = isFutureDay
                ? 'Future dates cannot be logged.'
                : 'This day has already been approved and cannot be edited.';
        } else {
            editBtn.classList.remove('disabled');
            editBtn.style.opacity = '1';
            editBtn.style.pointerEvents = 'auto';
            editBtn.title = '';
        }
    }

    const projFilter = document.getElementById('supervisor_daily_project_filter');
    let selectedProjectFilter = '';
    if (projFilter) {
        if (window.selectedInternId) {
            projFilter.classList.remove('d-none');
            const prevValue = projFilter.value;
            const uniqueProjects = [...new Set((data?.entries || []).map(e => String(e.projectName || '').trim()).filter(Boolean))].sort();
            projFilter.innerHTML = `<option value="">All Projects</option>` +
                uniqueProjects.map(name => `<option value="${escapeCalendarText(name)}">${escapeCalendarText(name)}</option>`).join('');
            if (prevValue && uniqueProjects.includes(prevValue)) {
                projFilter.value = prevValue;
            }
            selectedProjectFilter = projFilter.value;
        } else {
            projFilter.classList.add('d-none');
            projFilter.value = '';
        }
    }

    const allEntries = Array.isArray(data?.entries) ? data.entries : [];
    const displayEntries = selectedProjectFilter
        ? allEntries.filter(e => String(e.projectName || '').trim() === selectedProjectFilter)
        : allEntries;

    if (!data || displayEntries.length === 0) {
        if (thead) {
            thead.style.display = 'none';
        }
        tableBody.innerHTML = `
            <tr>
                <td colspan="6" class="p-4 border-0">
                    <div style="background-color: #FDF8F8; padding: 60px 20px; border-radius: 12px; text-align: center; border: 1px solid #F5E6E6;">
                        <i class="bi bi-exclamation-triangle-fill" style="font-size: 2.8rem; color: #B8474E;"></i>
                        <h4 class="mt-4 fw-bolder" style="color: #3F4254; font-size: 1.15rem;">Daily Activities Not Found</h4>
                        ${holidayNotice}
                        ${leaveBanner}
                        <p class="text-muted mt-2 mb-0" style="font-size: 0.95rem; font-weight: 500;">${selectedProjectFilter ? 'No activities match the selected project filter.' : 'No activities recorded for this date. Please log your tasks to<br>proceed.'}</p>
                    </div>
                </td>
            </tr>
        `;
        return;
    }

    if (thead) {
        thead.style.display = '';
    }
    let rowsHtml = displayEntries.map(entry => `
        <tr class="align-middle" style="border-bottom: 1px solid #F1F4F9;">
            <td class="p-4 text-center"><span class="fs-6 fw-bolder text-gray-800">${entry.durationFormatted}</span></td>
            <td class="p-4"><span class="fw-bold text-gray-700">${entry.projectName}</span></td>
            <td class="p-4"><span class="text-gray-600">${entry.applicationUsed || '-'}</span></td>
            <td class="p-4"><div style="max-width:300px" class="text-gray-600">${entry.taskDescription}</div></td>
            <td class="p-4"><span class="text-gray-600">${entry.projectLeadName}</span></td>
            <td class="p-4"><span class="text-gray-600">${entry.location}</span></td>
        </tr>
    `).join('');

    if (holidayNotice || leaveBanner) {
        rowsHtml = `<tr><td colspan="6" class="p-4">${holidayNotice}${leaveBanner}</td></tr>${rowsHtml}`;
    }

    if (data.supervisorRemark && data.supervisorRemark !== '[APPROVED]') {
        rowsHtml += `
            <tr>
                <td colspan="6" class="p-4 border-0">
                    <div style="background-color: #FFF5F8; border-left: 4px solid #D31145; padding: 16px; border-radius: 0 8px 8px 0;">
                        <h6 class="fw-bolder mb-1" style="color: #D31145;"><i class="bi bi-chat-left-text-fill me-2"></i>Supervisor's Remark</h6>
                        <p class="mb-0 text-dark" style="font-size: 0.9rem;">${data.supervisorRemark}</p>
                    </div>
                </td>
            </tr>
        `;
    }

    tableBody.innerHTML = rowsHtml;
}

async function syncProfileInfo() {
    const data = await fetchAPI('timesheet/dashboard');
    if (data) {
        employeeInfo = data;
        
        const internLabel = document.getElementById('intern_name_label');
        const supervisorLabel = document.getElementById('supervisor_name_label');
        
        if (internLabel) internLabel.innerText = data.employeeName || data.EmployeeName;
        if (supervisorLabel) supervisorLabel.innerText = data.supervisorName || data.SupervisorName;
    }
}

function toggleDatePopup(event) {
    event.stopPropagation();
    closeDatePopup();
    pickerDate = new Date(currentDate);

    const trigger = event.currentTarget || event.target;
    const popover = document.getElementById('popover_' + activeView);
    const backdrop = document.getElementById('datepicker_focal_backdrop');

    if (popover && backdrop) {
        renderPickerLayout(popover);
        
        // ANCHOR BELOW THE TRIGGER (Centered for 290px width)
        const rect = trigger.getBoundingClientRect();
        popover.style.position = 'fixed';
        popover.style.top = (rect.bottom + 10) + 'px';
        popover.style.left = (rect.left + (rect.width / 2) - 145) + 'px';

        popover.classList.add('active');
        backdrop.classList.add('active');
    }
}

function renderPickerLayout(popover) {
    if (activeView === 'monthly') {
        const label = popover.querySelector('#picker_year_label');
        if (label) label.innerText = pickerDate.getFullYear();
    } else {
        const grid = popover.querySelector('.datepicker-grid-7');
        const header = popover.querySelector('.datepicker-header-title');
        if (!grid || !header) return;

        header.innerText = `${englishMonths[pickerDate.getMonth()]} ${pickerDate.getFullYear()}`;
        const y = pickerDate.getFullYear(), m = pickerDate.getMonth();
        const firstDay = new Date(y, m, 1).getDay();
        const totalDays = new Date(y, m + 1, 0).getDate();

        grid.innerHTML = '<div class="datepicker-day-head">MO</div><div class="datepicker-day-head">TU</div><div class="datepicker-day-head">WE</div><div class="datepicker-day-head">TH</div><div class="datepicker-day-head">FR</div><div class="datepicker-day-head">SA</div><div class="datepicker-day-head">SU</div>';
        const offset = (firstDay === 0) ? 6 : firstDay - 1;
        for (let i = 0; i < offset; i++) grid.innerHTML += '<div class="datepicker-day-cell text-muted opacity-25">-</div>';

        for (let i = 1; i <= totalDays; i++) {
            const thisDate = new Date(y, m, i);
            let stateClass = "";

            if (activeView === 'weekly') {
                const rangeEnd = new Date(currentDate);
                rangeEnd.setDate(currentDate.getDate() + 6);
                if (thisDate.toDateString() === currentDate.toDateString()) stateClass = "range-start";
                else if (thisDate.toDateString() === rangeEnd.toDateString()) stateClass = "range-end";
                else if (thisDate > currentDate && thisDate < rangeEnd) stateClass = "range-mid";
            } else if (activeView === 'daily' && thisDate.toDateString() === currentDate.toDateString()) {
                stateClass = "selected";
            }

            grid.innerHTML += `<div class="datepicker-day-cell ${stateClass}" onclick="event.stopPropagation(); executePickerSelection(${i})">${i}</div>`;
        }
    }
}

function movePickerTime(offset) {
    (activeView === 'monthly') ? pickerDate.setFullYear(pickerDate.getFullYear() + offset) : pickerDate.setMonth(pickerDate.getMonth() + offset);
    renderPickerLayout(document.getElementById('popover_' + activeView));
}

function executePickerSelection(day) {
    currentDate = new Date(pickerDate.getFullYear(), pickerDate.getMonth(), day);
    renderCurrentState();
    closeDatePopup();
}

function selectMonth(monthShort) {
    const monthsShort = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    currentDate = new Date(pickerDate.getFullYear(), monthsShort.indexOf(monthShort), 1);
    renderCurrentState();
    closeDatePopup();
}

function closeDatePopup() {
    document.querySelectorAll('.datepicker-popover').forEach(p => p.classList.remove('active'));
    document.getElementById('datepicker_focal_backdrop').classList.remove('active');
}

// DURATION SPINNER LOGIC (AIA PREMIUM)
let selectedHH = "00";
let selectedMM = "00";

function toggleDurationPicker(input, event) {
    event.stopPropagation();
    const popover = input.closest('td').querySelector('.duration-picker-popover');
    const isActive = popover.classList.contains('active');

    // CLOSE ALL TYPES OF POPOVERS
    document.querySelectorAll('.duration-picker-popover, .aia-select-popover').forEach(p => p.classList.remove('active'));
    document.querySelectorAll('.aia-select-trigger').forEach(t => t.classList.remove('active'));

    if (!isActive) popover.classList.add('active');

    // Parse current value
    const match = input.value.match(/(\d+)h\s+(\d+)m/);
    if (match) {
        selectedHH = match[1];
        selectedMM = match[2];
    }
}

function selectHH(el, h) {
    selectedHH = h.toString().padStart(2, '0');
    el.closest('.duration-items-scroll').querySelectorAll('.duration-item').forEach(i => i.classList.remove('selected'));
    el.classList.add('selected');

    // INSTANT UPDATE
    const input = el.closest('td').querySelector('.duration-trigger');
    if (input) {
        input.value = `${selectedHH}h ${selectedMM}m`;
        calculateTotalLogHours();
    }
}

function selectMM(el, m) {
    selectedMM = m.toString().padStart(2, '0');
    el.closest('.duration-items-scroll').querySelectorAll('.duration-item').forEach(i => i.classList.remove('selected'));
    el.classList.add('selected');

    // INSTANT UPDATE
    const input = el.closest('td').querySelector('.duration-trigger');
    if (input) {
        input.value = `${selectedHH}h ${selectedMM}m`;
        calculateTotalLogHours();
    }

    // AUTO CLOSE (FINAL STEP)
    el.closest('.duration-picker-popover').classList.remove('active');
}

function confirmDuration(btn) {
    const input = btn.closest('td').querySelector('.duration-trigger');
    if (input) {
        input.value = `${selectedHH}h ${selectedMM}m`;
    }
    btn.closest('.duration-picker-popover').classList.remove('active');
}

function toggleAiaSelect(trigger, event) {
    event.stopPropagation();
    const wrap = trigger.closest('.aia-custom-select-wrap');
    const popover = wrap.querySelector('.aia-select-popover');
    const isActive = popover.classList.contains('active');

    // CLOSE EVERYTHING ELSE FIRST
    document.querySelectorAll('.aia-select-popover, .duration-picker-popover').forEach(p => p.classList.remove('active'));
    document.querySelectorAll('.aia-select-trigger').forEach(t => t.classList.remove('active'));

    if (!isActive) {
        popover.classList.add('active');
        trigger.classList.add('active');
    }
}

function selectAiaOption(option) {
    const wrap = option.closest('.aia-custom-select-wrap');
    const trigger = wrap.querySelector('.aia-select-trigger');
    const hiddenInput = wrap.querySelector('.aia-select-value');
    const hiddenIdInput = wrap.querySelector('.aia-select-id');
    const val = option.getAttribute('data-value');
    const id = option.getAttribute('data-id');
    const lead = option.getAttribute('data-lead');
    const leadId = option.getAttribute('data-lead-id');

    trigger.querySelector('.trigger-text').innerText = val;
    hiddenInput.value = val;
    if (hiddenIdInput) hiddenIdInput.value = id;

    const row = option.closest('tr');
    if (lead && row) {
        const leadInput = row.querySelector('input[placeholder="Project Lead"]');
        if (leadInput) leadInput.value = lead;

        const leadIdInput = row.querySelector('.aia-select-lead-id');
        if (leadIdInput) leadIdInput.value = leadId || "1";
    }

    wrap.querySelectorAll('.aia-select-option').forEach(o => o.classList.remove('selected'));
    option.classList.add('selected');

    wrap.querySelector('.aia-select-popover').classList.remove('active');
    trigger.classList.remove('active');
}

function renderEmptyEntryPlaceholder(tbody) {
    if (!tbody) return;
    tbody.innerHTML = `<tr class="empty-entry-row"><td colspan="7" class="text-center py-8 text-muted fw-semibold">All entries removed. Click <strong>Save Timesheet</strong> to clear this day's log, or click <strong>Add Entry</strong> to add a task.</td></tr>`;
}

function removeLogEntryRow(button) {
    const tbody = document.getElementById('log_entry_tbody');
    const row = button?.closest('tr');
    if (row) row.remove();
    calculateTotalLogHours();
    if (tbody) {
        const remainingRows = tbody.querySelectorAll('tr:not(.mock-off-row):not(.empty-entry-row)');
        if (remainingRows.length === 0) {
            renderEmptyEntryPlaceholder(tbody);
        }
    }
}

function addNewLogEntry(existingData = null) {
    const tbody = document.getElementById('log_entry_tbody');
    if (!tbody) return;
    tbody.querySelectorAll('.empty-entry-row').forEach(r => r.remove());

    const projectHtml = (window.projectsList || []).map(p => 
        `<div class="aia-select-option ${existingData && existingData.projectId == p.id ? 'selected' : ''}" 
              data-id="${p.id}" data-value="${p.name}" data-lead="${p.projectLeader}" 
              onclick="selectAiaOption(this)">${p.name}</div>`
    ).join('');


    const row = document.createElement('tr');
    row.className = "align-middle";
    row.innerHTML = `
        <td class="p-4 position-relative">
            <div class="d-flex align-items-center justify-content-center gap-2">
                <input type="text" class="entry-input text-center duration-trigger" value="${existingData ? existingData.durationFormatted : '00h 00m'}" style="width:100px; cursor:pointer" readonly onclick="toggleDurationPicker(this, event)">
            </div>
            <div class="duration-picker-popover shadow-lg">
                <div class="duration-columns">
                    <div class="duration-col"><span class="duration-col-label">HH</span><div class="duration-items-scroll">${Array.from({ length: 24 }, (_, i) => `<div class="duration-item" onclick="selectHH(this, ${i})">${i.toString().padStart(2, '0')}</div>`).join('')}</div></div>
                    <div class="duration-col"><span class="duration-col-label">MM</span><div class="duration-items-scroll">${Array.from({ length: 12 }, (_, i) => `<div class="duration-item" onclick="selectMM(this, ${i * 5})">${(i * 5).toString().padStart(2, '0')}</div>`).join('')}</div></div>
                </div>
            </div>
        </td>
        <td class="p-4">
            <div class="aia-custom-select-wrap">
                <div class="aia-select-trigger" onclick="toggleAiaSelect(this, event)"><span class="trigger-text">${existingData ? existingData.projectName : 'Select Project'}</span><i class="bi bi-chevron-down"></i></div>
                <div class="aia-select-popover">
                    ${projectHtml || '<div class="p-4 text-muted small">No projects found</div>'}
                </div>
                <input type="hidden" class="aia-select-value" value="${existingData ? existingData.projectName : ''}">
                <input type="hidden" class="aia-select-id" value="${existingData ? existingData.projectId : ''}">
                <input type="hidden" class="aia-select-lead-id" value="${existingData ? existingData.projectLeadId : ''}">
            </div>
        </td>
        <td class="p-4"><input type="text" class="entry-input" placeholder="App Used" value="${existingData ? existingData.applicationUsed : ''}"></td>
        <td class="p-4"><textarea class="entry-input" style="height:48px; min-height:48px" placeholder="Describe what you do....">${existingData ? existingData.taskDescription : ''}</textarea></td>
        <td class="p-4"><input type="text" class="entry-input bg-light-gray" placeholder="Project Lead" value="${existingData ? existingData.projectLeadName : ''}" readonly></td>
        <td class="p-4">
            <div class="aia-custom-select-wrap">
                <div class="aia-select-trigger" onclick="toggleAiaSelect(this, event)"><span class="trigger-text">${existingData ? (existingData.location === 1 ? 'WFH' : 'AIA Central') : 'Location'}</span><i class="bi bi-chevron-down"></i></div>
                <div class="aia-select-popover">
                    <div class="aia-select-option ${existingData && existingData.location === 0 ? 'selected' : ''}" data-id="0" data-value="AIA Central" onclick="selectAiaOption(this)">AIA Central (Office)</div>
                    <div class="aia-select-option ${existingData && existingData.location === 1 ? 'selected' : ''}" data-id="1" data-value="WFH" onclick="selectAiaOption(this)">WFH</div>
                </div>
                <input type="hidden" class="aia-select-value" value="${existingData ? (existingData.location === 1 ? 'WFH' : 'AIA Central') : ''}">
                <input type="hidden" class="aia-select-id" value="${existingData ? existingData.location : ''}">
            </div>
        </td>
        <td class="p-4 text-center">
            <button class="btn btn-icon btn-light-danger btn-sm rounded-circle h-35px w-35px" onclick="removeLogEntryRow(this)"><i class="bi bi-trash-fill"></i></button>
        </td>
    `;
    tbody.appendChild(row);
    calculateTotalLogHours();
}

function calculateTotalLogHours() {
    const totalLabel = document.getElementById('total_log_hours');
    if (!totalLabel) return;

    let totalMinutes = 0;
    const inputs = document.querySelectorAll('.duration-trigger');
    
    inputs.forEach(input => {
        const val = input.value || "00h 00m";
        const match = val.match(/(\d+)h\s+(\d+)m/);
        if (match) {
            totalMinutes += parseInt(match[1]) * 60 + parseInt(match[2]);
        }
    });

    const hh = Math.floor(totalMinutes / 60);
    const mm = totalMinutes % 60;
    totalLabel.innerText = `${hh.toString().padStart(2, '0')}h ${mm.toString().padStart(2, '0')}m`;
}

document.addEventListener('click', (e) => {
    // Universal cleanup for any click outside popovers
    if (!e.target.closest('.duration-picker-popover') && !e.target.closest('.duration-trigger') && !e.target.closest('.aia-custom-select-wrap')) {
        document.querySelectorAll('.duration-picker-popover, .aia-select-popover').forEach(p => p.classList.remove('active'));
        document.querySelectorAll('.aia-select-trigger').forEach(t => t.classList.remove('active'));
    }
});

async function initEntryPage() {
    const label = document.getElementById('entry_date_label');
    if (!label) return;

    const urlParams = new URLSearchParams(window.location.search);
    let dateStr = urlParams.get('date');
    if (!dateStr) dateStr = formatLocalDateKey(new Date());

    const targetDate = parseLocalDateKey(dateStr) || new Date(dateStr);
    const englishDays = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    const englishMonths = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    label.innerText = `${englishDays[targetDate.getDay()]}, ${targetDate.getDate()} ${englishMonths[targetDate.getMonth()]} ${targetDate.getFullYear()}`;

    const tbody = document.getElementById('log_entry_tbody');
    if (!window.selectedInternId && new Date(targetDate.getFullYear(), targetDate.getMonth(), targetDate.getDate()) > getTodayLocalMidnight()) {
        if (tbody) {
            tbody.innerHTML = '<tr><td colspan="7" class="text-center text-warning fw-bold py-8">Future dates cannot be logged. Please select today or an earlier date.</td></tr>';
        }
        document.querySelectorAll('.btn-add-row, .save-footer-sticky .btn-standard-primary').forEach(button => {
            button.disabled = true;
        });
        return;
    }
    try {
        const [projectData, dailyData] = await Promise.all([
            fetchAPI('timesheet/projects'),
            fetchAPI(`timesheet/daily?date=${dateStr}`)
        ]);

        if (!projectData || !dailyData) {
            if (tbody) {
                tbody.innerHTML = '<tr><td colspan="7" class="text-center text-danger py-8">Unable to load timesheet data. Check your connection and sign-in, then refresh.</td></tr>';
            }
            document.querySelectorAll('.btn-add-row, .save-footer-sticky .btn-standard-primary').forEach(button => {
                button.disabled = true;
            });
            return;
        }

        window.projectsList = projectData;
        if (tbody) {
            tbody.innerHTML = '';
            const entries = dailyData.entries || dailyData.Entries || [];
            const savedOffDay = entries.some(entry =>
                (entry.applicationUsed || entry.ApplicationUsed) === 'SYSTEM'
                && (entry.durationMinutes ?? entry.DurationMinutes) === 0);
            const workEntries = entries.filter(entry =>
                (entry.applicationUsed || entry.ApplicationUsed) !== 'SYSTEM');

            if (savedOffDay) {
                window.selectDayTypeToggle?.('off');
            } else if (workEntries.length > 0) {
                workEntries.forEach(entry => addNewLogEntry(entry));
            } else {
                addNewLogEntry();
            }
        }

        const leaveContainer = document.getElementById('entry_leave_info_container');
        if (leaveContainer) {
            const leaveBannerHtml = renderDailyLeaveBanner(dailyData.leaves || dailyData.Leaves || [], {
                allowEntryHint: true
            });
            if (leaveBannerHtml) {
                leaveContainer.innerHTML = leaveBannerHtml;
                leaveContainer.style.display = 'block';
            } else {
                leaveContainer.innerHTML = '';
                leaveContainer.style.display = 'none';
            }
        }

        const remarkContainer = document.getElementById('entry_supervisor_remark_container');
        const supervisorRemark = dailyData.supervisorRemark || dailyData.SupervisorRemark;
        if (remarkContainer) {
            if (supervisorRemark && supervisorRemark !== '[APPROVED]') {
                const wrapper = document.createElement('div');
                wrapper.style.cssText = 'background-color: #FFF5F8; border-left: 4px solid #D31145; padding: 16px; border-radius: 0 8px 8px 0;';
                const heading = document.createElement('h6');
                heading.className = 'fw-bolder mb-1';
                heading.style.color = '#D31145';
                heading.textContent = "Supervisor's Remark";
                const remark = document.createElement('p');
                remark.className = 'mb-0 text-dark';
                remark.style.fontSize = '0.95rem';
                remark.textContent = supervisorRemark;
                wrapper.append(heading, remark);
                remarkContainer.replaceChildren(wrapper);
                remarkContainer.style.display = 'block';
            } else {
                remarkContainer.style.display = 'none';
            }
        }

        syncProfileInfo();
        calculateTotalLogHours();
    } catch (error) {
        console.error('Unable to initialize the daily timesheet entry:', error);
        if (tbody) {
            tbody.innerHTML = '<tr><td colspan="7" class="text-center text-danger py-8">An unexpected error occurred while loading the timesheet. Refresh the page to try again.</td></tr>';
        }
        document.querySelectorAll('.btn-add-row, .save-footer-sticky .btn-standard-primary').forEach(button => {
            button.disabled = true;
        });
        showToast('Unable to load the daily timesheet. Please refresh the page and try again.', 'error');
    }
}

// --- DATA PERSISTENCE & BASIC VALIDATION ---

/**
 * Basic Validation for Daily Timesheet Entry
 * Moves "basic" checks to frontend to prevent "lemot" performance.
 * Keeps "complex" checks for the backend.
 */
let stashedWorkingRows = "";

function toggleDayType(radio) {
    const tbody = document.getElementById('log_entry_tbody');
    const footerBar = document.querySelector('.btn-save-footer');
    const addBtnContainer = document.querySelector('.p-8.border-top');
    const type = radio.value;

    if (type !== 'working') {
        const currentRows = tbody.querySelectorAll('tr:not(.autofill-row)');
        if (currentRows.length > 0) {
            stashedWorkingRows = tbody.innerHTML;
        }

        let label = (type === 'holiday' ? "Public Holiday" : "Day Off");
        tbody.innerHTML = `
            <tr class="autofill-row align-middle bg-light-gray">
                <td class="text-center py-8"><span class="fw-boldest text-gray-400">00h 00m</span></td>
                <td><span class="badge badge-light-dark px-4 py-2 fw-boldest fs-9">${label.toUpperCase()}</span></td>
                <td class="text-center"><span class="text-gray-300">---</span></td>
                <td class="py-8"><span class="fw-bold text-gray-400 italic">${label}: No activities required for today.</span></td>
                <td class="text-center"><span class="text-gray-300">---</span></td>
                <td class="text-center"><span class="text-gray-300">---</span></td>
                <td class="text-center"><i class="bi bi-dash-lg text-gray-300"></i></td>
            </tr>
        `;

        if (footerBar) footerBar.style.display = 'none';
        if (addBtnContainer) addBtnContainer.style.display = 'none';
        document.querySelector('.entry-table-wrap').style.opacity = "0.7";
    } else {
        if (stashedWorkingRows) {
            tbody.innerHTML = stashedWorkingRows;
        } else {
            tbody.innerHTML = "";
            addNewLogEntry();
        }

        if (footerBar) footerBar.style.display = 'flex';
        if (addBtnContainer) addBtnContainer.style.display = 'block';
        document.querySelector('.entry-table-wrap').style.opacity = "1";
    }
}

async function fetchAPI(endpoint, options = {}) {
    const controller = new AbortController();
    const timeoutId = setTimeout(() => controller.abort(), 60000); // Increased to 60s timeout


    try {
        const token = window.aiaAuth?.get()?.token || window.aiaAuth?.getToken?.() || localStorage.getItem('aia_jwt_token');
        const response = await fetch(`${API_BASE_URL}/${endpoint}`, {
            ...options,
            signal: controller.signal,
            cache: 'no-store', // Prevent aggressive browser caching of GET requests
            headers: {
                'Content-Type': 'application/json',
                'Authorization': token ? `Bearer ${token}` : '',
                ...options.headers
            }
        });
        clearTimeout(timeoutId);

        if (response.status === 401) {
            console.error('401 Unauthorized in timesheet-management');
            showToast('Your session has expired. Please sign in again.', 'error');
            return null;
        }

        const result = await response.json();
        
        if (!response.ok || (result && (result.isError || result.IsError))) {
            let errorMsg = result.statusMessage || result.StatusMessage || result.message || result.Message;
            
            // If there are detailed validation errors in 'content', display them
            if (result.content && Array.isArray(result.content)) {
                errorMsg = result.content.join('\n');
            } else if (result.Content && Array.isArray(result.Content)) {
                errorMsg = result.Content.join('\n');
            }
            
            showToast(errorMsg || 'Access Denied: Please contact your administrator.', 'error');
            return null;
        }


        return result.content || result.data || result;
    } catch (error) {
        clearTimeout(timeoutId);
        console.error('API Error:', error);
        if (error.name === 'AbortError') {
            showToast('Request timed out after 60 seconds. Please check your connection or server status.', 'error');

        } else {
            showToast('Network error or server is unreachable.', 'error');
        }
        return null;
    }
}

function getEmployeeTimesheetReturnUrl(fallbackUrl = '/Timesheet/Employee/Management') {
    if (typeof window.getTimesheetPreviousUrl === 'function') {
        return window.getTimesheetPreviousUrl(fallbackUrl);
    }

    const safeFallback = (typeof fallbackUrl === 'string' && fallbackUrl.toLowerCase().startsWith('/timesheet/employee'))
        ? fallbackUrl
        : '/Timesheet/Employee/Management';
    if (!document.referrer) return safeFallback;

    try {
        const previousPage = new URL(document.referrer);
        if (previousPage.origin !== window.location.origin
            || previousPage.pathname === window.location.pathname
            || !previousPage.pathname.toLowerCase().startsWith('/timesheet/employee')) {
            return safeFallback;
        }

        return `${previousPage.pathname}${previousPage.search}${previousPage.hash}`;
    } catch (error) {
        console.error('Unable to determine the previous timesheet page:', error);
        return safeFallback;
    }
}

function returnToEmployeeTimesheetPreviousPage(fallbackUrl = '/Timesheet/Employee/Management') {
    if (typeof window.timesheetGoBack === 'function') {
        window.timesheetGoBack(fallbackUrl);
        return;
    }
    window.location.href = getEmployeeTimesheetReturnUrl(fallbackUrl);
}

async function saveDailyTimesheet() {
    const urlParams = new URLSearchParams(window.location.search);
    let dateStr = urlParams.get('date');
    if (!dateStr) {
        dateStr = formatLocalDateKey(new Date());
    }

    const dayType = document.getElementById('day_type_select')?.value
        || document.querySelector('input[name="day_type"]:checked')?.value
        || 'working';
    const rows = document.querySelectorAll('#log_entry_tbody tr:not(.mock-off-row):not(.empty-entry-row)');
    let entries = [];
    let totalMinutes = 0;

    // IF WORKING: Validate rows when present; allow saving 0 rows to clear the day's entries.
    if (dayType === 'working') {
    for (const row of rows) {
        const durationStr = row.querySelector('.duration-trigger')?.value || "00h 00m";
        const projectIdRaw = row.querySelector('.aia-select-id')?.value;
        const appUsed = row.querySelector('input[placeholder="App Used"]')?.value || "";
        const taskDescription = row.querySelector('textarea')?.value || "";
        const projectLeadIdRaw = row.querySelector('.aia-select-lead-id')?.value || "1";
        
        // Find the second custom select (Location)
        const selects = row.querySelectorAll('.aia-custom-select-wrap');
        const locationIdRaw = selects.length > 1 ? selects[1].querySelector('.aia-select-id')?.value || "0" : "0";

        // Basic Validation
        if (durationStr === "00h 00m") {
            showToast("Work duration cannot be 00h 00m.", 'error');
            return;
        }
        if (!projectIdRaw || projectIdRaw === "0") {
            showToast("Please select a project for all entries.", 'error');
            return;
        }
            if (!appUsed.trim()) {
                showToast("Application used cannot be empty.", 'error');
                return;
            }
        if (!taskDescription.trim()) {
            showToast("Task description cannot be empty.", 'error');
            return;
        }
            if (!projectLeadIdRaw || projectLeadIdRaw === "0") {
                showToast("Please ensure a project lead is assigned.", 'error');
                return;
            }
            if (locationIdRaw === "") {
                showToast("Please select a location for all entries.", 'error');
                return;
            }

        const match = durationStr.match(/(\d+)h\s+(\d+)m/);
        const mins = match ? (parseInt(match[1]) * 60 + parseInt(match[2])) : 0;
        totalMinutes += mins;

        entries.push({
            durationMinutes: mins,
                projectId: parseInt(projectIdRaw) || 0,
            applicationUsed: appUsed,
            taskDescription: taskDescription,
                projectLeadId: parseInt(projectLeadIdRaw) || 0,
                location: parseInt(locationIdRaw) || 0
        });
    }

    if (totalMinutes > 1440) {
        app.loading.hide();
        showToast("Total daily duration cannot exceed 24 hours.", 'error');
        return;
    }
    } else {
        // HOLIDAY or OFF: No entries needed
        entries = []; 
    }

    app.loading.show('Saving Daily Entry...');
    let result;
    try {
        result = await fetchAPI('timesheet/entry', {
            method: 'POST',
            body: JSON.stringify({
                date: dateStr,
                dayType: dayType,
                entries: entries
            })
        });
    } finally {
        app.loading.hide();
    }

    if (result) {
        window.location.href = `/Timesheet/Employee/Management?view=daily&date=${dateStr}`;
    }
}


/**
 * Basic Validation for Monthly Submission
 */
async function submitTimesheetApproval() {
    const isCertified = document.getElementById('certify_check')?.checked;
    if (!isCertified) {
        showToast("Please certify the accuracy of your timesheet before submitting.", 'error');
        return;
    }

    const y = currentDate.getFullYear();
    const m = currentDate.getMonth() + 1;

    // 1. Basic Validation: Future Month
    const today = new Date();
    today.setHours(today.getHours() + 7);
    if (y > today.getFullYear() || (y === today.getFullYear() && m > (today.getMonth() + 1))) {
        showToast(`You cannot submit timesheet for a future period.`, 'error');
        return;
    }

    // 2. API Call (Complex validations like missing days are handled in Backend)
    app.loading.show('Submitting Timesheet...');
    const result = await fetchAPI('timesheet/submit', {
        method: 'POST',
        body: JSON.stringify({
            year: y,
            month: m
        })
    });
    app.loading.hide();

    if (result) {
        // Close modal first
        const modalEl = document.getElementById('modal_review_submit');
        const modal = bootstrap.Modal.getInstance(modalEl);
        if (modal) modal.hide();

        Swal.fire({
            title: 'Submitted!',
            text: 'Your timesheet has been sent to your supervisor for verification.',
            icon: 'success',
            confirmButtonColor: '#D31145'
        }).then(() => {
            renderCurrentState(); // Refresh grid state
        });
    }
}

// --- DASHBOARD DATA RENDERING ---

async function initDashboard() {
    try {
        const data = await fetchAPI('timesheet/dashboard');
        if (!data) return;

        const h = new Date().getHours();
        let g = "Good Morning";
        if (h >= 12 && h < 17) g = "Good Afternoon";
        else if (h >= 17) g = "Good Evening";
        
        const actualData = data.content || data.Content || data.data || data;
        window.dashboardData = actualData; // Store for global access

        // 1. Greeting
        const welcomeEl = document.getElementById('welcome_text');
        if (welcomeEl) {
            let eName = actualData.employeeName || actualData.EmployeeName || "User";
            // Clean up any potential role suffixes just in case
            eName = eName.replace(/\s(Intern|Admin|Supervisor)$/i, "");
            eName = eName.trim().split(/\s+/)[0];
            welcomeEl.textContent = `${g}, ${eName}`;
        }

        // 2. Status Card
        const statusCard = document.getElementById('active_status_label');
        if (statusCard) {
            const cms = actualData.currentMonthSubmission || actualData.CurrentMonthSubmission;
            if (cms) {
                document.getElementById('active_period').innerText = `${cms.monthName} ${cms.year}`;
                
                const activeDeadline = document.getElementById('active_deadline');
                if (activeDeadline) activeDeadline.innerText = `${cms.daysRemaining} Days Remaining`;

                // Map API status string to design badge
                const s = (cms.status || 'Not Submitted').toLowerCase();
                let cls = 'badge-pill-draft';
                let icon = 'bi-file-earmark-text';
                let label = cms.status || 'Not Submitted';

                if (s.includes('waiting') || s.includes('approval')) {
                    cls = 'badge-pill-needs-approval';
                    icon = 'bi-clock';
                    label = 'Needs Approval';
                } else if (s.includes('approved')) {
                    cls = 'badge-pill-approved';
                    icon = 'bi-check-circle-fill';
                    label = 'Approved';
                } else if (s.includes('revision') || s.includes('rejected')) {
                    cls = 'badge-pill-rejected';
                    icon = 'bi-x-circle-fill';
                    label = 'Rejected';
                }

                statusCard.className = `badge-pill-status ${cls}`;
                statusCard.innerHTML = `<i class="bi ${icon}"></i> ${label}`;
            }
        }

        // 3. Project Allocations
        renderProjectAllocations(actualData.projectAllocations || actualData.ProjectAllocations);

        // 4. To Do List Rendering
        renderToDoList(actualData.todoTasks || actualData.TodoTasks);

    } catch (err) {
        console.error("Dashboard Init Error:", err);
    }
}

function renderProjectAllocations(allocations) {
    const container = document.getElementById('allocation_container');
    const totalEl = document.getElementById('total_hours_display');
    if (!container || !allocations) return;

    if (allocations.length === 0) return;

    let totalMins = 0;
    const colors = ['#D31145', '#181C32', '#009EF7', '#50CD89', '#F1416C', '#7239EA'];
    let htmlBuffer = '';

    allocations.forEach((p, idx) => {
        const pMins = p.totalMinutes || p.TotalMinutes || 0;
        totalMins += pMins;
        const hrs = (pMins / 60).toFixed(1); // One decimal for clarity
        const perc = p.allocationPercentage || p.AllocationPercentage || 10;
        const c = colors[idx % colors.length];
        const pName = p.projectName || p.ProjectName || "Project";

        htmlBuffer += `
           <div class="proj-card">
               <div class="proj-label" title="Project Name">${pName}</div>
               <div class="proj-hours">
                   <span class="num">${hrs}</span>
                   <span class="unit">h</span>
               </div>
               <div class="mt-auto">
                   <div class="fs-9 text-muted fw-bold mb-1">Total Logged Hours</div>
                   <div class="proj-bar-container">
                       <div class="proj-bar-inner" style="width: ${perc}%; background: ${c};"></div>
                   </div>
               </div>
           </div>
        `;
    });
    container.innerHTML = htmlBuffer;
    if (totalEl) totalEl.innerText = (totalMins / 60).toFixed(0) + ' h';
}

function renderToDoList(tasks) {
    const todoContent = document.querySelector('.todo-content');
    const progressText = document.querySelector('.todo-footer .text-brand-red');
    const progressBar = document.getElementById('todo_progress_bar');
    
    if (!todoContent) return;

    if (!todoContent.dataset.taskActionsBound) {
        todoContent.addEventListener('change', event => {
            const checkbox = event.target.closest('[data-task-toggle]');
            if (checkbox) toggleTask(Number(checkbox.dataset.taskToggle), checkbox);
        });
        todoContent.addEventListener('click', event => {
            const deleteButton = event.target.closest('[data-task-delete]');
            if (deleteButton) deleteTask(Number(deleteButton.dataset.taskDelete), deleteButton);
        });
        todoContent.dataset.taskActionsBound = 'true';
    }

    const normalizedTasks = Array.isArray(tasks) ? tasks.map(task => {
        const rawPriority = task.priority ?? task.Priority ?? 'Low';
        const priority = typeof rawPriority === 'number'
            ? (rawPriority === 2 ? 'High' : rawPriority === 1 ? 'Medium' : 'Low')
            : String(rawPriority);
        return {
            id: Number(task.id ?? task.Id),
            taskName: String(task.taskName ?? task.TaskName ?? ''),
            dueDate: task.dueDate ?? task.DueDate ?? '',
            priority,
            isCompleted: Boolean(task.isCompleted ?? task.IsCompleted)
        };
    }) : [];

    todoContent.classList.toggle('todo-content--scrollable', normalizedTasks.length > 0);

    if (normalizedTasks.length === 0) {
        todoContent.innerHTML = `
            <div class="my-auto">
                <img src="/assets/media/illustrations/sigma-1/17.png" class="todo-illustration" alt="" />
                <span class="fs-6 mb-1 d-block">No tasks yet. Add one!</span>
                <p class="text-muted fs-8 fw-bold">Keep track of your daily priorities.</p>
            </div>
        `;
        if (progressText) progressText.innerText = "0 of 0 tasks completed";
        if (progressBar) progressBar.style.width = "0%";
        return;
    }

    const completedCount = normalizedTasks.filter(task => task.isCompleted).length;
    const totalCount = normalizedTasks.length;
    const progress = Math.round((completedCount / totalCount) * 100);

    if (progressText) progressText.innerText = `${completedCount} of ${totalCount} tasks completed`;
    if (progressBar) progressBar.style.width = `${progress}%`;

    todoContent.innerHTML = `
        <div class="w-100 mt-2">
            ${normalizedTasks.map(task => `
                <div class="d-flex align-items-center mb-4 p-4 rounded-4 ${task.isCompleted ? 'bg-light-success bg-opacity-10' : 'bg-white border shadow-sm'}" style="transition: all 0.2s">
                    <div class="form-check form-check-custom form-check-solid me-4">
                        <input class="form-check-input h-20px w-20px" type="checkbox" data-task-toggle="${Number.isSafeInteger(task.id) && task.id > 0 ? task.id : ''}" aria-label="${task.isCompleted ? 'Mark task incomplete' : 'Mark task complete'}" ${task.isCompleted ? 'checked' : ''} ${Number.isSafeInteger(task.id) && task.id > 0 ? '' : 'disabled'} />
                    </div>
                    <div class="flex-grow-1 text-start">
                        <span class="fw-boldest fs-6 ${task.isCompleted ? 'text-decoration-line-through text-gray-500' : 'text-gray-800'}">${escapeCalendarText(task.taskName)}</span>
                        <div class="mt-1">
                            ${task.dueDate ? `<span class="text-muted fs-9 fw-bold"><i class="bi bi-calendar-event fs-9 me-1"></i>${escapeCalendarText(task.dueDate)}</span>` : ''}
                        </div>
                    </div>
                    <div class="d-flex align-items-center gap-3">
                        <span class="badge badge-light-${task.priority === 'High' ? 'danger' : (task.priority === 'Medium' ? 'warning' : 'success')} fs-9 px-2 py-1">${escapeCalendarText(task.priority)}</span>
                        <button type="button" class="btn btn-icon btn-active-light-danger btn-sm w-30px h-30px" data-task-delete="${Number.isSafeInteger(task.id) && task.id > 0 ? task.id : ''}" aria-label="Delete task" ${Number.isSafeInteger(task.id) && task.id > 0 ? '' : 'disabled'}>
                            <i class="bi bi-trash fs-6"></i>
                        </button>
                    </div>
                </div>
            `).join('')}
        </div>
    `;
}

async function toggleTask(taskId, checkbox) {
    if (!Number.isSafeInteger(taskId) || taskId <= 0) {
        showToast('This task has an invalid ID. Refresh the dashboard and try again.', 'error');
        if (checkbox) checkbox.checked = !checkbox.checked;
        return;
    }

    if (checkbox) checkbox.disabled = true;
    try {
        const result = await fetchAPI(`timesheet/todos/${taskId}/toggle`, { method: 'PATCH' });
        if (result) {
            await initDashboard();
        } else if (checkbox) {
            checkbox.checked = !checkbox.checked;
        }
    } finally {
        if (checkbox?.isConnected) checkbox.disabled = false;
    }
}

async function deleteTask(taskId, button) {
    if (!Number.isSafeInteger(taskId) || taskId <= 0) {
        showToast('This task has an invalid ID. Refresh the dashboard and try again.', 'error');
        return;
    }

    if (button) button.disabled = true;
    try {
        const result = await fetchAPI(`timesheet/todos/${taskId}`, { method: 'DELETE' });
        if (result) {
            await initDashboard();
        }
    } finally {
        if (button?.isConnected) button.disabled = false;
    }
}

/* --- NEW TASK MODAL LOGIC --- */
let taskPickerDate = new Date();
let selectedTaskDate = new Date();
let selectedPriority = 2; // Default HIGH

function initTaskModal() {
    renderTaskDaySelector();
    const trigger = document.getElementById('new_task_btn');
    if (trigger && !trigger.dataset.modalHandlerBound) {
        trigger.addEventListener('click', openNewTaskModal);
        trigger.dataset.modalHandlerBound = 'true';
    }
}

function openNewTaskModal() {
    const modalEl = document.getElementById('modal_new_task');
    if (!modalEl || !window.bootstrap?.Modal) {
        showToast('The New Task dialog is unavailable. Please refresh the page and try again.', 'error');
        return;
    }

    const modal = bootstrap.Modal.getInstance(modalEl) || new bootstrap.Modal(modalEl);
    modal.show();
}

function jumpToToday() {
    taskPickerDate = new Date();
    selectedTaskDate = new Date();
    renderTaskDaySelector();
}

function jumpToNextWeek() {
    const nextWeek = new Date(taskPickerDate);
    nextWeek.setDate(taskPickerDate.getDate() + 7);
    taskPickerDate = nextWeek;
    renderTaskDaySelector();
}

function renderTaskDaySelector() {
    const selector = document.getElementById('task_day_selector');
    const monthLabel = document.getElementById('task_month_label');
    if (!selector || !monthLabel) return;

    const mName = englishMonths[taskPickerDate.getMonth()];
    monthLabel.innerText = `${mName} ${taskPickerDate.getFullYear()}`;
    
    // HYBRID PICKER: Clicking Month Label triggers full monthly picker
    monthLabel.style.cursor = "pointer"; // Ensure it shows pointer
    monthLabel.onclick = (e) => {
        pickerDate = new Date(taskPickerDate);
        activeView = 'daily'; // Set to daily so picking a day updates the current view
        executePickerSelection = (day) => {
            selectedTaskDate = new Date(pickerDate.getFullYear(), pickerDate.getMonth(), day);
            taskPickerDate = new Date(selectedTaskDate);
            renderTaskDaySelector();
            closeDatePopup();
        };
        toggleDatePopup(e);
    };
    
    selector.innerHTML = "";
    
    // Find Monday of the current taskPickerDate week
    const start = new Date(taskPickerDate);
    const day = start.getDay();
    const diff = start.getDate() - day + (day === 0 ? -6 : 1);
    start.setDate(diff);

    for (let i = 0; i < 7; i++) {
        const d = new Date(start);
        d.setDate(start.getDate() + i);
        
        const isSelected = d.toDateString() === selectedTaskDate.toDateString();
        const dateKey = formatLocalDateKey(d);
        
        // Use real tasks to show status indicators if available
        // dashboardData is likely available globally from initDashboard
        const hasTask = window.dashboardData?.todoTasks?.some(t => t.dueDate === dateKey) || false;
        
        const dayName = englishDaysShort[d.getDay()].toUpperCase();
        
        const item = document.createElement('div');
        item.className = `day-item ${isSelected ? 'selected' : ''} ${hasTask ? 'has-task' : ''}`;
        item.onclick = () => {
            selectedTaskDate = new Date(d);
            renderTaskDaySelector();
        };
        item.innerHTML = `
            <span class="day-name">${dayName}</span>
            <span class="day-num">${d.getDate()}</span>
            <div class="day-dot"></div>
        `;
        selector.appendChild(item);
    }
}

function moveTaskPickerDate(offset) {
    taskPickerDate.setDate(taskPickerDate.getDate() + (offset * 7));
    renderTaskDaySelector();
}

function selectTaskPriority(el) {
    document.querySelectorAll('.priority-item').forEach(p => p.classList.remove('selected'));
    el.classList.add('selected');
    selectedPriority = parseInt(el.getAttribute('data-priority'));
}

async function confirmNewTask() {
    const taskNameInput = document.getElementById('task_name_input');
    const taskName = taskNameInput.value.trim();

    if (!taskName) {
        showToast("Please enter a task objective.", 'error');
        return;
    }

    const payload = {
        taskName: taskName,
        dueDate: formatLocalDateKey(selectedTaskDate),
        priority: selectedPriority
    };

    const confirmBtn = document.querySelector('.btn-confirm');
    if (confirmBtn) confirmBtn.disabled = true;

    const result = await fetchAPI('timesheet/todos', {
        method: 'POST',
        headers: {
            'Content-Type': 'application/json'
        },
        body: JSON.stringify(payload)
    });

    if (result) {
        const modalEl = document.getElementById('modal_new_task');
        const modal = bootstrap.Modal.getInstance(modalEl);
        if (modal) modal.hide();
        
        taskNameInput.value = ""; // Reset input
        initDashboard(); // Refresh tasks without page reload
    }
    if (confirmBtn) confirmBtn.disabled = false;
}

document.addEventListener('DOMContentLoaded', () => {
    applyInitialTimesheetQueryParams();
    // Dispatch inits
    setTimeout(() => {
        if (document.getElementById('monthly_grid_container') && !document.getElementById('intern_list_dropdown')) renderCurrentState();
        if (document.getElementById('intern_name_label')) syncProfileInfo();
        if (document.getElementById('entry_date_label')) initEntryPage();
        if (document.getElementById('welcome_text')) initDashboard();
    }, 50);
});

function showReviewModal() {
    const periodLabel = document.getElementById('review_period_label');
    if (periodLabel) {
        const m = englishMonths[currentDate.getMonth()];
        periodLabel.innerText = `${m} ${currentDate.getFullYear()}`;
    }
    const modalEl = document.getElementById('modal_review_submit');
    if (modalEl) {
        let modal = bootstrap.Modal.getInstance(modalEl);
        if (!modal) modal = new bootstrap.Modal(modalEl);
        modal.show();
    }
}
