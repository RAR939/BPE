"""Browser acceptance against deterministic HTTP fixtures (no backend)."""
from copy import deepcopy
from pathlib import Path
import re, subprocess, time, urllib.request
from urllib.parse import urlparse, unquote, parse_qs
from playwright.sync_api import sync_playwright, expect

ROOT = Path(__file__).resolve().parents[1]
BASE = 'http://127.0.0.1:5187'
ID = '00000000-0000-4000-8000-000000000010'
KEY = 'department-approval'
AT = '2026-01-01T00:00:00Z'
NODES = ['SecretaryReview','SupervisorReview']
# A compact valid BPMN diagram with DI for marker tests; not production demo XML.
XML = '''<?xml version="1.0" encoding="UTF-8"?>
<bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" id="Defs" targetNamespace="http://bpe.test">
<bpmn:process id="P" isExecutable="true">
<bpmn:startEvent id="Start"/><bpmn:parallelGateway id="Split"/>
<bpmn:userTask id="SecretaryReview" name="Секретарь"/><bpmn:userTask id="SupervisorReview" name="Руководитель"/>
<bpmn:parallelGateway id="Join"/><bpmn:endEvent id="Approved"/>
<bpmn:sequenceFlow id="F1" sourceRef="Start" targetRef="Split"/><bpmn:sequenceFlow id="F2" sourceRef="Split" targetRef="SecretaryReview"/><bpmn:sequenceFlow id="F3" sourceRef="Split" targetRef="SupervisorReview"/><bpmn:sequenceFlow id="F4" sourceRef="SecretaryReview" targetRef="Join"/><bpmn:sequenceFlow id="F5" sourceRef="SupervisorReview" targetRef="Join"/><bpmn:sequenceFlow id="F6" sourceRef="Join" targetRef="Approved"/>
</bpmn:process><bpmndi:BPMNDiagram id="Diagram"><bpmndi:BPMNPlane id="Plane" bpmnElement="P">
''' + ''.join(f'<bpmndi:BPMNShape id="{n}_di" bpmnElement="{n}"><dc:Bounds x="{x}" y="{y}" width="{w}" height="{h}"/></bpmndi:BPMNShape>' for n,x,y,w,h in [('Start',40,132,36,36),('Split',120,125,50,50),('SecretaryReview',240,40,120,80),('SupervisorReview',240,180,120,80),('Join',430,125,50,50),('Approved',550,132,36,36)]) + ''.join(f'<bpmndi:BPMNEdge id="F{i}_di" bpmnElement="F{i}">'+''.join(f'<di:waypoint x="{x}" y="{y}"/>' for x,y in pts)+'</bpmndi:BPMNEdge>' for i,pts in enumerate([[(76,150),(120,150)],[(145,125),(145,80),(240,80)],[(145,175),(145,220),(240,220)],[(360,80),(455,80),(455,125)],[(360,220),(455,220),(455,175)],[(480,150),(550,150)]],1)) + '</bpmndi:BPMNPlane></bpmndi:BPMNDiagram></bpmn:definitions>'

class Mock:
    def __init__(self):
        self.instance = None; self.history = []; self.calls = []; self.receipts = {}; self.conflict = False; self.drop_start = False
    def record(self, kind, actor, node=None, task=None):
        self.history.append(dict(sequence=len(self.history)+1,kind=kind,at=AT,actorId=actor,status=self.instance['status'],nodeId=node,fromNodeId=None,toNodeId=None,taskId=task))
    def finish_task(self, node, actor, approved=True):
        self.instance['activeNodeIds'].remove(node); self.instance['revision']+=1
        self.instance['results'][node]={'approved':approved}; self.record('TaskCompleted',actor,node,ID+':'+node)
        if not self.instance['activeNodeIds']:
            self.instance['status']='Completed'; self.instance['outcome']='Approved' if all(self.instance['results'][n]['approved'] for n in NODES) else 'Rejected'; self.record('Completed','system')
    def handle(self, route):
        req=route.request; u=urlparse(req.url); path=unquote(u.path); actor=req.headers.get('x-user-id'); body=req.post_data_json if req.method=='POST' else None
        self.calls.append((req.method,u.path,actor,body))
        def reply(data,status=200): route.fulfill(status=status,json=deepcopy(data),content_type='application/problem+json' if status>=400 else 'application/json')
        def problem(code='invalid_state',status=409): reply(dict(type='about:blank',title='Conflict',status=status,detail='Состояние изменилось',code=code),status)
        assert actor in ('student','secretary','supervisor'), actor
        if path=='/api/users':
            return reply([dict(id='student', name='Студент', role='initiator'), dict(id='secretary', name='Секретарь', role='executor'), dict(id='supervisor', name='Руководитель', role='administrator')])
        if path=='/api/roles':
            return reply([dict(id='initiator', name='Инициатор', permissions=['start-process']), dict(id='executor', name='Исполнитель', permissions=[]), dict(id='administrator', name='Администратор', permissions=['start-process','publish-process','manage-instances','manage-users'])])
        if path=='/api/definitions': return reply([dict(key=KEY,name='Согласование',latestVersion=2)])
        if path.startswith('/api/definitions/'):
            assert path in (f'/api/definitions/{KEY}/versions/1', f'/api/definitions/{KEY}/versions/2'),path
            version = int(path.rsplit('/',1)[1])
            return reply(dict(key=KEY,version=version,name='Согласование',bpmnXml=XML,nodeSettings={'Start': {'inputFields': {'title': 'string', 'description': 'string'}}, 'SecretaryReview': {'resultFields': {'approved': 'boolean'}}, 'SupervisorReview': {'resultFields': {'approved': 'boolean'}}},transitionSettings={},publishedAt=AT))
        if path=='/api/tasks':
            assert parse_qs(u.query)=={'assigneeId':[actor]}
            node={'secretary':NODES[0],'supervisor':NODES[1]}.get(actor)
            return reply([dict(id=ID+':'+node,instanceId=ID,nodeId=node,assigneeId=actor,status='Open',result=None)] if self.instance and node in self.instance['activeNodeIds'] else [])
        if req.method=='GET':
            if path==f'/api/instances/{ID}': return reply(self.instance)
            if path==f'/api/instances/{ID}/history': return reply(self.history)
        assert isinstance(body,dict) and re.fullmatch(r'[0-9a-f-]{36}',body['commandId'])
        receipt=(actor,body['commandId']); fingerprint=(path,body)
        if receipt in self.receipts:
            old,answer,status=self.receipts[receipt]; assert fingerprint==old; return reply(answer,status)
        status=200
        if path=='/api/instances':
            assert actor=='student' and set(body)=={'commandId','definitionKey','version','input'} and body['version']==1 and body['definitionKey']==KEY and set(body['input'])=={'title','description'}
            valid=bool(body['input']['title'].strip()); self.history=[]
            self.instance=dict(id=ID,definitionKey=KEY,version=1,status='Running' if valid else 'Completed',activeNodeIds=NODES.copy() if valid else [],revision=3,outcome=None if valid else 'Rejected',input=body['input'],results={'ValidateRequest':{'valid':valid}},createdBy=actor)
            self.record('Started',actor);status=201
        elif path.startswith('/api/tasks/'):
            node=path.split(':')[-1].split('/')[0]; assert set(body)=={'commandId','result'} and type(body['result']['approved']) is bool
            assert actor=={'SecretaryReview':'secretary','SupervisorReview':'supervisor'}[node]
            if self.conflict:
                self.conflict=False; self.finish_task(node,actor); return problem()
            if self.instance['status']!='Running' or node not in self.instance['activeNodeIds']: return problem()
            self.finish_task(node,actor,body['result']['approved'])
        else:
            assert actor in ('student','supervisor') and set(body)=={'commandId'}
            action=path.rsplit('/',1)[1]; assert action in ('pause','resume','cancel')
            self.instance['status']={'pause':'Paused','resume':'Running','cancel':'Cancelled'}[action];self.instance['revision']+=1
            if action=='cancel':self.instance['activeNodeIds']=[]
            self.record({'pause':'Paused','resume':'Resumed','cancel':'Cancelled'}[action],actor)
        self.receipts[receipt]=(deepcopy(fingerprint),deepcopy(self.instance),status)
        if self.drop_start and path=='/api/instances': self.drop_start=False; return route.abort('failed')
        return reply(self.instance,status)

def check(page):
    mock=Mock(); page.route('**/api/**',mock.handle)
    page.goto(BASE); expect(page.get_by_role('heading',name='Запуск процесса')).to_be_visible()
    user=page.get_by_label('Демопользователь'); expect(user).to_have_value('student')
    expect(page.get_by_label('Версия')).to_have_value('2'); page.get_by_label('Версия').select_option('1')
    page.get_by_label('Название заявки').fill('Согласовать тему проекта'); page.get_by_label('Описание').fill('Движок')
    mock.drop_start=True; page.get_by_role('button',name='Запустить').click(); expect(page.get_by_role('alert')).to_contain_text('network_error')
    page.get_by_role('button',name='Запустить').click(); expect(page).to_have_url(re.compile('/instances/'+ID+'$'))
    starts=[c for c in mock.calls if c[0]=='POST' and c[1]=='/api/instances']; assert len(starts)==2 and starts[0][3]==starts[1][3]
    expect(page.locator('.bpe-active')).to_have_count(2); expect(page.get_by_test_id('instance-status')).to_contain_text('Running')
    page.get_by_role('button',name='Пауза',exact=True).click(); expect(page.get_by_test_id('instance-status')).to_contain_text('Paused')
    page.get_by_role('button',name='Возобновить').click(); expect(page.get_by_test_id('instance-status')).to_contain_text('Running')
    # Secretary completes in a second tab while the student watches polling.
    second=page.context.new_page(); second.route('**/api/**',mock.handle); second.goto(BASE+'/tasks')
    second.get_by_label('Демопользователь').select_option('secretary'); expect(second.get_by_role('heading',name=NODES[0])).to_be_visible()
    second.get_by_label('Решение',exact=True).select_option('true'); second.get_by_role('button',name='Завершить задачу').click(); expect(second.get_by_text('Актуальный экземпляр:')).to_contain_text('Running'); second.close()
    expect(page.locator('.bpe-active')).to_have_count(1,timeout=7000)
    expect(page.locator('.bpe-active')).to_have_attribute('data-element-id',NODES[1])
    user.select_option('supervisor'); page.get_by_role('link',name='Задачи',exact=True).click()
    expect(page.get_by_role('heading',name=NODES[1])).to_be_visible(); page.get_by_label('Решение',exact=True).select_option('true'); page.get_by_role('button',name='Завершить задачу').click()
    expect(page.get_by_text('Актуальный экземпляр:')).to_contain_text('Completed'); page.get_by_role('link',name='Открыть экземпляр').click()
    expect(page.get_by_test_id('instance-status')).to_contain_text('Completed'); expect(page.locator('.bpe-active')).to_have_count(0)
    expect(page.get_by_text('Approved',exact=True)).to_be_visible(); expect(page.get_by_role('cell',name='TaskCompleted',exact=True)).to_have_count(2)
    # Second run: secretary conflict must clear stale task and show current status.
    user.select_option('student');page.get_by_role('link',name='Запуск').click();page.get_by_label('Версия').select_option('1');page.get_by_label('Название заявки').fill('Вторая заявка');page.get_by_role('button',name='Запустить').click()
    expect(page.locator('.bpe-active')).to_have_count(2)
    user.select_option('secretary');page.get_by_role('link',name='Задачи',exact=True).click();expect(page.get_by_role('heading',name=NODES[0])).to_be_visible();mock.conflict=True
    page.get_by_label('Решение',exact=True).select_option('true'); page.get_by_role('button',name='Завершить задачу').click();expect(page.get_by_role('alert')).to_contain_text('invalid_state');expect(page.get_by_text('Открытых задач нет.')).to_be_visible();expect(page.get_by_text('Актуальный экземпляр:')).to_contain_text('Running')
    page.get_by_role('link',name='Открыть экземпляр').click();expect(page.locator('.bpe-active')).to_have_count(1)
    user.select_option('student');page.get_by_role('button',name='Отменить').click();expect(page.get_by_test_id('instance-status')).to_contain_text('Cancelled');expect(page.locator('.bpe-active')).to_have_count(0)
    # Blank title is intentionally submitted, not blocked by browser validation.
    page.get_by_role('link',name='Запуск').click();page.get_by_label('Версия').select_option('1');page.get_by_role('button',name='Запустить').click();expect(page.get_by_test_id('instance-status')).to_contain_text('Completed');expect(page.get_by_text('Rejected',exact=True)).to_be_visible()
    assert all(body['version']==1 for method,path,actor,body in mock.calls if method=='POST' and path=='/api/instances')
    print('Browser fixtures passed: roles, pinned version, 2→1→0 markers, retry, pause/resume/cancel, conflict, history, empty title.')

if __name__=='__main__':
    # Vite must be installed locally; don't allow npx to fetch undeclared tools.
    vite=ROOT/'node_modules'/'vite'/'bin'/'vite.js'
    if not vite.exists(): raise SystemExit('Blocked: node_modules/vite absent. Run npm ci first.')
    with open(ROOT/'ui-vite.log','w',encoding='utf-8') as log:
        proc=subprocess.Popen(['node',str(vite),'--host','127.0.0.1','--port','5187','--strictPort'],cwd=ROOT,stdout=log,stderr=subprocess.STDOUT)
        try:
            for i in range(60):
                if proc.poll() is not None: raise RuntimeError('Vite exited; see ui-vite.log')
                try:
                    with urllib.request.urlopen(BASE,timeout=1): break
                except OSError: time.sleep(.25)
            else: raise RuntimeError('Vite unavailable')
            with sync_playwright() as p:
                browser=p.chromium.launch();page=browser.new_context().new_page();check(page);browser.close()
        finally:
            proc.terminate();proc.wait(timeout=10)
