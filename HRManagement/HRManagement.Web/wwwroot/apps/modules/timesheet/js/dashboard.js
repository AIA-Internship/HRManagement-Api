/**
 * Supervisor Dashboard Module
 * AIA PROFESSIONAL CLEAN OVERHAUL (MATCHING MOCKUP)
 */

let allocationChart = null;
const AIA_COLORS = ['#C0214B', '#F1B25C', '#519C42', '#86A3E8', '#181C32', '#009EF7', '#50CD89'];

const supervisorEnglishMonths = ["JANUARY", "FEBRUARY", "MARCH", "APRIL", "MAY", "JUNE", "JULY", "AUGUST", "SEPTEMBER", "OCTOBER", "NOVEMBER", "DECEMBER"];

async function initSupervisorDashboard() {
    renderProfileOverview();
    const data = await fetchSupervisorAPI('timesheet/supervisor/dashboard');
    if (!data) {
        return;
    }

    renderBanner(data);
    renderTopPendingApprovals(data.pendingApprovals);
    renderPivotTable(data.internHoursBreakdown);
    renderAllocationDonut(data.projectAllocations);
    setupDropdownFilter(data.internHoursBreakdown);
}

function renderBanner(data) {
    const welcomeEl = document.getElementById('welcome_text');
    const activeLabel = document.getElementById('active_intern_count_label');

    if (welcomeEl && data.supervisorName) {
        const hour = new Date().getHours();
        const greeting = hour < 12 ? 'Good Morning' : hour < 17 ? 'Good Afternoon' : 'Good Evening';
        const firstName = String(data.supervisorName).trim().split(/\s+/)[0];
        welcomeEl.textContent = `${greeting}, ${firstName}`;
    }
    if (activeLabel) activeLabel.innerText = `${data.totalActiveInterns || 0} active members`;
}

function renderProfileOverview(fallbackRole = 'Supervisor') {
    const nameElement = document.getElementById('profile_overview_name');
    const emailElement = document.getElementById('profile_overview_email');
    const avatarElement = document.getElementById('profile_overview_avatar');
    if (!nameElement || !emailElement || !avatarElement) return;

    const user = window.aiaAuth?.getUserInfo() || {};
    const name = user.fullName
        || user.fullname
        || user.name
        || user.unique_name
        || user['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name']
        || fallbackRole;
    const email = user.email
        || user['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress']
        || user['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/email']
        || 'Profile details';

    nameElement.textContent = String(name);
    emailElement.textContent = email;
    avatarElement.textContent = String(name).trim().charAt(0).toUpperCase() || fallbackRole.charAt(0);
}

function renderDashboardError(message) {
    const errorMessage = message || 'Unable to load timesheet overview. Please refresh the page or try again later.';
    const pending = document.getElementById('top_pending_container');
    const header = document.getElementById('breakdown_header_row');
    const body = document.getElementById('breakdown_body');
    const legend = document.getElementById('donut_legends');

    if (pending) pending.innerHTML = `<tr><td colspan="2" class="text-center py-8 text-danger">${errorMessage}</td></tr>`;
    if (header) header.innerHTML = '<th>INTERN HOURS</th>';
    if (body) body.innerHTML = `<tr><td class="text-center py-8 text-danger">${errorMessage}</td></tr>`;
    if (legend) legend.innerHTML = `<div class="text-danger text-center py-8">${errorMessage}</div>`;
}


function renderTopPendingApprovals(pendingApprovals) {
    const container = document.getElementById('top_pending_container');
    const badge = document.getElementById('pending_count_badge');
    if (!container) return;
    container.innerHTML = '';

    const total = Array.isArray(pendingApprovals) ? pendingApprovals.length : 0;
    if (badge) badge.textContent = total;

    if (!Array.isArray(pendingApprovals) || pendingApprovals.length === 0) {
        container.innerHTML = `
            <tr><td colspan="2" class="text-center py-8" style="color: #C4CAD4; font-size: 0.85rem; font-weight: 600;">
                All caught up! No pending approvals.
            </td></tr>`;
        return;
    }

    const MONTHS = ["January","February","March","April","May","June","July","August","September","October","November","December"];

    const html = pendingApprovals.map(item => {
        const period = `${MONTHS[(item.month || 1) - 1]} ${item.year}`;
        const reviewUrl = item.submissionId > 0
            ? `/Timesheet/Supervisor/Review?id=${item.submissionId}`
            : `/Timesheet/Supervisor/Review?employeeId=${item.employeeId}&month=${item.month}&year=${item.year}`;

        return `
            <tr style="cursor: pointer;" onclick="window.location.href='${reviewUrl}'" class="table-row-hover">
                <td class="ps-8 fw-bold text-dark fs-7 py-4">${item.employeeName}</td>
                <td class="text-end pe-8 fw-bold text-dark fs-7 py-4">${period}</td>
            </tr>
        `;
    }).join('');

    container.innerHTML = html;
}


function renderPivotTable(breakdown) {
    const headerRow = document.getElementById('breakdown_header_row');
    const tbody = document.getElementById('breakdown_body');
    if (!headerRow || !tbody) return;

    if (!Array.isArray(breakdown) || breakdown.length === 0) {
        headerRow.innerHTML = `<th>ONGOING PROJECTS</th><th>STATUS</th>`;
        tbody.innerHTML = '<tr><td colspan="2" class="text-center py-10 opacity-25">No activity found</td></tr>';
        return;
    }

    // PERFORMANCE: Use Set for O(1) project collection
    const projectsSet = new Set();
    breakdown.forEach(b => {
        if(b.projectMinutes) {
            Object.keys(b.projectMinutes).forEach(p => projectsSet.add(p));
        }
    });

    const projectsArr = Array.from(projectsSet).sort();

    // Calculate dynamic column width so max 3 interns fit in the viewport
    const wrapper = document.querySelector('.table-responsive-breakdown');
    const containerWidth = wrapper ? wrapper.clientWidth : 800;
    // 180px is the sticky column width. Divide remaining by 3.
    const internColWidth = Math.max(150, Math.floor((containerWidth - 180) / 3));

    // PERFORMANCE: Pre-calculate Header HTML
    let headerHTML = '<th class="text-start ps-8 py-5 sticky-col-header" style="color: #A1A5B7;">ONGOING PROJECTS</th>' + 
                     breakdown.map(i => `<th class="text-center py-5" style="min-width: ${internColWidth}px; width: ${internColWidth}px; color:#A1A5B7;">${i.employeeName}</th>`).join('');
    headerRow.innerHTML = headerHTML;

    // PERFORMANCE: Pre-calculate Body HTML using joined strings
    const bodyHTML = projectsArr.map(project => {
        const projectNameHtml = project.toUpperCase();
        const cells = breakdown.map(intern => {
            const mins = (intern.projectMinutes && intern.projectMinutes[project]) ? intern.projectMinutes[project] : 0;
            const hrs = (mins / 60).toFixed(1);
            return (mins === 0) ? `<td class="text-center py-5"><span style="color: #E1E3EA;">0.0</span></td>` : `<td class="text-center py-5 fw-boldest">${hrs}</td>`;
        }).join('');
        return `<tr><td class="text-start ps-8 py-5 fw-bolder text-muted fs-8 sticky-col">${projectNameHtml}</td>${cells}</tr>`;
    }).join('');

    tbody.innerHTML = bodyHTML;
}

function renderAllocationDonut(allocations) {
    const canvas = document.getElementById('allocation_donut_chart');
    if(!canvas) return;
    
    const legendContainer = document.getElementById('donut_legends');
    if(legendContainer) legendContainer.innerHTML = '';
    if (allocationChart) allocationChart.destroy();

    if (!allocations || allocations.length === 0) {
        if(legendContainer) legendContainer.innerHTML = '<div class="text-muted text-center py-20 fs-7 fw-boldest">NO USAGE DATA FOUND.</div>';
        const valueEl = document.getElementById('donut_total_value');
        if(valueEl) valueEl.innerText = "0%";
        
        // Render Empty Gray Ring Placeholder
        allocationChart = new Chart(canvas.getContext('2d'), {
            type: 'doughnut',
            data: {
                labels: ['No Data'],
                datasets: [{
                    data: [100],
                    backgroundColor: ['#F1F4F9'],
                    borderWidth: 0
                }]
            },
            options: { cutout: '80%', plugins: { legend: { display: false }, tooltip: { enabled: false } }, maintainAspectRatio: false }
        });
        return;
    }

    // Calculate Actual Total and Update Center Text
    const total = allocations.reduce((sum, item) => sum + (item.allocationPercentage || 0), 0);
    const valueEl = document.getElementById('donut_total_value');
    if(valueEl) valueEl.innerText = `${total}%`;

    if(legendContainer) {
        allocations.forEach((item, idx) => {
            const color = AIA_COLORS[idx % AIA_COLORS.length];
            legendContainer.innerHTML += `
                <div class="d-flex align-items-center justify-content-between bg-light rounded px-4 py-3">
                    <div class="d-flex align-items-center gap-3 fw-bold text-muted fs-8">
                        <div style="width: 8px; height: 8px; border-radius: 50%; background: ${color};"></div>
                        ${item.projectName}
                    </div>
                    <div class="fw-boldest text-dark fs-7">${item.allocationPercentage}%</div>
                </div>
            `;
        });
    }

    allocationChart = new Chart(canvas.getContext('2d'), {
        type: 'doughnut',
        data: {
            labels: allocations.map(a => a.projectName),
            datasets: [{
                data: allocations.map(a => a.allocationPercentage),
                backgroundColor: AIA_COLORS.slice(0, allocations.length),
                borderWidth: 0,
                hoverOffset: 15
            }]
        },
        options: {
            cutout: '80%',
            plugins: { legend: { display: false } },
            maintainAspectRatio: false
        }
    });
}

function setupDropdownFilter(breakdown) {
    const dropdown = document.getElementById('intern_filter_dropdown');
    if(!dropdown) return;
    dropdown.innerHTML = '<option value="">All Intern</option>';
    (Array.isArray(breakdown) ? breakdown : []).forEach(i => {
        dropdown.innerHTML += `<option value="${i.employeeId}">${i.employeeName}</option>`;
    });

    dropdown.addEventListener('change', async (e) => {
        const empId = e.target.value;
        const url = empId ? `timesheet/supervisor/dashboard?FilterEmployeeId=${empId}` : 'timesheet/supervisor/dashboard';
        const newData = await fetchSupervisorAPI(url);
        if (newData) renderPivotTable(newData.internHoursBreakdown);
    });
}

async function fetchSupervisorAPI(endpoint) {
    try {
        const session = window.aiaAuth?.get();
        if (!session?.token) {
            throw new Error('Your session has expired. Please sign in again.');
        }

        const baseUrl = (window.timesheetApiBaseUrl || 'https://localhost:7089').replace(/\/+$/, '');
        const response = await fetch(`${baseUrl}/api/${endpoint}`, {
            cache: 'no-store',
            headers: { 'Authorization': `Bearer ${session.token}` }
        });
        const json = await response.json();

        if (!response.ok || json.isError || json.IsError) {
            const message = json.statusMessage || json.StatusMessage || json.message || json.Message;
            throw new Error(message || `Request failed (${response.status}).`);
        }

        return json.content || json.Content || json.data || json;
    } catch (error) {
        console.error('Supervisor dashboard request failed:', error);
        renderDashboardError(error.message || 'Unable to connect to the server.');
        return null;
    }
}

function renderLiveActivity(activities) {
    const tbody = document.getElementById('live_activity_tbody');
    if (!tbody) return;

    if (!activities || activities.length === 0) {
        tbody.innerHTML = '<tr><td colspan="5" class="text-center py-10 text-muted">No recent activity detected.</td></tr>';
        return;
    }

    tbody.innerHTML = activities.map(a => `
        <tr>
            <td>
                <div class="d-flex align-items-center">
                    <div class="symbol symbol-35px symbol-circle me-3">
                        <span class="symbol-label bg-light-danger text-danger fw-boldest">${a.employeeName.charAt(0)}</span>
                    </div>
                    <div class="d-flex flex-column">
                        <span class="text-dark fw-boldest fs-7">${a.employeeName}</span>
                        <span class="text-muted fs-9">Just now</span>
                    </div>
                </div>
            </td>
            <td><span class="badge badge-light-primary fw-boldest fs-9">${a.projectName}</span></td>
            <td><div class="text-gray-600 fs-7 text-truncate" style="max-width: 250px;" title="${a.taskDescription}">${a.taskDescription}</div></td>
            <td class="text-center"><span class="text-dark fw-boldest fs-7">${a.durationFormatted}</span></td>
            <td class="text-end text-muted fs-8 fw-bold">${a.entryDate}</td>
        </tr>
    `).join('');
}


document.addEventListener('DOMContentLoaded', () => {
    const path = window.location.pathname.toLowerCase();
    if (path.includes('/supervisor/dashboard')) {
        initSupervisorDashboard();
    } else if (path.includes('/employee/dashboard')) {
        renderProfileOverview('Employee');
    }
});
