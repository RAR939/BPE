import test from 'node:test'
import assert from 'node:assert/strict'
import { createApiClient, ApiError } from '../src/shared/api/client.ts'
import { executeCommand } from '../src/shared/commands.ts'

const commandId = '00000000-0000-4000-8000-000000000001'
const id = '00000000-0000-4000-8000-000000000010'
const input = { title: '', description: 'Движок' }
const instance = { id, definitionKey: 'department-approval', version: 1, status: 'Running', revision: 3,
  outcome: null, activeNodeIds: ['SecretaryReview','SupervisorReview'], input, results: {ValidateRequest:{valid:true}}, createdBy: 'student' }
const definition = { key: 'department-approval', version: 1, name: 'Согласование', bpmnXml: '<xml/>', nodeSettings:{}, transitionSettings:{}, publishedAt: '2026-01-01T00:00:00Z' }
const task = { id: id+':SecretaryReview', instanceId:id, nodeId:'SecretaryReview',assigneeId:'secretary',status:'Open',result:null }
const history = [{ sequence:1,kind:'Started',at:'2026-01-01T00:00:00Z',actorId:'student',status:'Running',nodeId:null,fromNodeId:null,toNodeId:null,taskId:null }]
function fixed(status, body) { return new Response(JSON.stringify(body), { status, headers: {'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json'} }) }

test('all 11 methods: exact paths, headers, fields and unwrapped results', async () => {
  let actor = 'student'; const api = createApiClient(() => actor)
  const start = { commandId, definitionKey: definition.key, version: 1, input }
  const publish = { commandId,bpmnXml:'<xml/>',nodeSettings:{},transitionSettings:{} }
  const complete = {commandId,result:{approved:false}}
  const c = {commandId}
  const cases = [
    ['GET','/api/definitions',undefined,[{key:definition.key,name:definition.name,latestVersion:2}],()=>api.listDefinitions(),'student',200],
    ['GET','/api/definitions/a%2Fb%20c/versions/1',undefined,definition,()=>api.getDefinition('a/b c',1),'student',200],
    ['POST','/api/definitions/department-approval/versions',publish,definition,()=>api.publishDefinition(definition.key,publish),'supervisor',201],
    ['POST','/api/instances',start,instance,()=>api.startInstance(start),'student',201],
    ['GET',`/api/instances/${id}`,undefined,instance,()=>api.getInstance(id),'student',200],
    ['GET',`/api/instances/${id}/history`,undefined,history,()=>api.getHistory(id),'secretary',200],
    ['GET','/api/tasks?assigneeId=secretary',undefined,[task],()=>api.listTasks('secretary'),'secretary',200],
    ['POST',`/api/tasks/${id}%3ASecretaryReview/complete`,complete,instance,()=>api.completeTask(task.id,complete),'secretary',200],
    ...['pause','resume','cancel'].map(action=>['POST',`/api/instances/${id}/${action}`,c,instance,()=>api[`${action}Instance`](id,c),'student',200]),
  ]
  for (const [method,path,body,response,call,user,status] of cases) {
    actor=user; let count=0
    globalThis.fetch=async (url,options)=>{count++; assert.equal(url,path);assert.equal(options.method,method);assert.equal(options.headers['X-User-Id'],user); assert.deepEqual(options.body === undefined ? undefined : JSON.parse(options.body),body); if(body) assert.equal(options.headers['Content-Type'],'application/json');return fixed(status,response)}
    assert.deepEqual(await call(),response); assert.equal(count,1)
  }
})
test('ProblemDetails, 422 errors, conflict and network failure', async () => {
  const api=createApiClient(()=> 'supervisor')
  for (const [status,code] of [[400,'bad_request'],[401,'unauthorized'],[403,'forbidden'],[404,'not_found'],[409,'invalid_state'],[409,'command_conflict'],[422,'invalid_definition'],[503,'store_unavailable']]) {
    const problem={type:'about:blank',title:'Ошибка',status,detail:'detail',code,...(status===422?{errors:[{code:'unsupported',message:'bad node',elementId:null}]}:{})}
    globalThis.fetch=async()=>fixed(status,problem)
    await assert.rejects(api.getInstance(id),e=>e instanceof ApiError && e.status===status && assert.deepEqual(e.problem,problem)===undefined)
  }
  globalThis.fetch=async()=>{throw new TypeError('offline')}
  await assert.rejects(api.listDefinitions(), e=>e instanceof ApiError && e.status===0 && e.problem.code==='network_error')
})
test('same uncertain command keeps UUID, success or conflict retires it, new actor/body gets new UUID', async()=>{
  const sent=[];const p={result:{approved:true}};const route='/api/tasks/example/complete';
  const failure=(status,code)=>new ApiError({type:'about:blank',title:'error',status,detail:'error',code})
  const send=(error)=>async id=>{sent.push(id);if(error)throw error;return instance}
  await assert.rejects(executeCommand('secretary',route,p,send(failure(0,'network_error'))))
  await assert.rejects(executeCommand('secretary',route,p,send(failure(503,'store_unavailable'))))
  await executeCommand('secretary',route,p,send())
  assert.match(sent[0],/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i)
  assert.equal(sent[0],sent[1]);assert.equal(sent[1],sent[2])
  await assert.rejects(executeCommand('secretary',route,p,send(failure(409,'invalid_state'))))
  await executeCommand('secretary',route,p,send());assert.notEqual(sent[2],sent[3]);assert.notEqual(sent[3],sent[4])
  await assert.rejects(executeCommand('secretary',route,p,send(failure(0,'network_error'))))
  await executeCommand('supervisor',route,p,send());await executeCommand('secretary',route,{result:{approved:false}},send());assert.notEqual(sent[5],sent[6]);assert.notEqual(sent[5],sent[7])
})
