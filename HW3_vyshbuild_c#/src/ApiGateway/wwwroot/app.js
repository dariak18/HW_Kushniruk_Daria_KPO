const upload = document.querySelector('#upload');
const search = document.querySelector('#search');
const message = document.querySelector('#message');
const searchMessage = document.querySelector('#searchMessage');
const reports = document.querySelector('#reports');
const labels = {Completed:'Проверка завершена',Stored:'Ожидает анализа',PendingStorage:'Сохранение не подтверждено',StorageUnavailable:'Хранилище недоступно',AnalysisUnavailable:'Анализ недоступен'};
async function api(url, options) {
  const response = await fetch(url, options);
  const body = await response.json().catch(() => ({}));
  if (!response.ok) throw Object.assign(new Error(body.detail || body.title || `Ошибка HTTP ${response.status}`), body);
  return body;
}
function node(tag, text, className) {
  const element = document.createElement(tag);
  element.textContent = text;
  if (className) element.className = className;
  return element;
}
async function loadReports(assignment) {
  searchMessage.textContent = 'Загрузка…';
  reports.replaceChildren();
  document.querySelector('#summary').textContent = '';
  try {
    const data = await api(`/assignments/${encodeURIComponent(assignment)}/reports`);
    document.querySelector('#summary').textContent = `Всего: ${data.total} · Успешно: ${data.passed} · Не прошло: ${data.failed} · Без отчёта: ${data.pendingOrUnavailable}`;
    searchMessage.textContent = data.total ? '' : 'Сдач пока нет.';
    data.submissions.forEach(({submission:s, report:r}) => {
      const card = node('article', '', 'report');
      card.append(node('h3', s.student), node('small', `${new Date(s.submittedAt).toLocaleString()} · ${s.id}`), node('p', ''));
      card.append(node('span', r ? (r.success ? 'Проверка пройдена' : 'Проверка не пройдена') : (labels[s.status] || s.status), `badge ${r ? (r.success ? 'passed' : 'failed') : ''}`));
      if (r) {
        const details = document.createElement('details');
        details.append(node('summary', 'Подробности проверки'));
        const list = document.createElement('ul');
        r.checks.forEach(c => list.append(node('li', `${c.passed ? '✓' : '✗'} ${c.message}`)));
        details.append(list); card.append(details);
      } else {
        if (s.error) card.append(node('p', s.error, 'error'));
        if (['Stored','AnalysisUnavailable'].includes(s.status)) {
          const retry = node('button', 'Повторить анализ');
          retry.onclick = async () => {
            retry.disabled = true;
            try { await api(`/submissions/${s.id}/retry`, {method:'POST'}); await loadReports(assignment); }
            catch(e) { searchMessage.textContent = e.message; retry.disabled = false; }
          };
          card.append(node('p',''),retry);
        }
      }
      if (!['PendingStorage','StorageUnavailable'].includes(s.status)) {
        const link = node('a', 'Скачать исходник');
        link.href = `/artifacts/${s.artifactId}/content`;
        card.append(node('p',''),link);
      }
      reports.append(card);
    });
  } catch(e) { searchMessage.textContent = e.message; }
}
upload.addEventListener('submit', async event => {
  event.preventDefault(); const button = upload.querySelector('button'); button.disabled = true;
  message.className = ''; message.replaceChildren(node('span','Файл загружается и проверяется…'));
  const form = new FormData(upload);
  try {
    const result = await api('/submissions', {method:'POST',body:form});
    message.textContent = result.report.success ? 'Проверка пройдена.' : 'Проверка не пройдена. Посмотрите подробности в отчёте.';
    search.elements.assignment.value = form.get('assignmentId').trim();
    await loadReports(search.elements.assignment.value);
  } catch(e) {
    message.className = 'error'; message.textContent = e.message + (e.submissionId ? ` ID сдачи: ${e.submissionId}.` : '');
    if(e.retryUrl) {
      const retry = node('button','Повторить анализ');
      retry.onclick = async () => {
        retry.disabled = true;
        try { await api(e.retryUrl,{method:'POST'}); message.textContent='Анализ завершён.'; await loadReports(form.get('assignmentId').trim()); }
        catch(error) { message.firstChild.textContent=error.message; retry.disabled=false; }
      };
      message.append(node('br',''),retry);
    }
  } finally { button.disabled = false; }
});
search.addEventListener('submit', event => {event.preventDefault(); loadReports(search.elements.assignment.value.trim());});
