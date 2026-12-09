import { createRoot } from 'react-dom/client'
import type { ComponentType } from 'react'
import { BrowserRouter, NavLink, Route, Routes, Link } from 'react-router-dom'
import { UserProvider, useUser, USERS } from './shared/user'
import type { DemoUserId } from './shared/api/contracts'
import { StartPage } from './execution/StartPage'
import { InstancePage } from './execution/InstancePage'
import { TasksPage } from './execution/TasksPage'
import './execution/styles.css'
const editors = import.meta.glob<{ EditorPage?: ComponentType }>('./editor/EditorPage.tsx', { eager: true })
const EditorPage = editors['./editor/EditorPage.tsx']?.EditorPage
function App() {
  const { userId, setUserId } = useUser()
  return <><header className="app-header"><Link className="brand" to="/">BPE <span>Движок процессов</span></Link><nav aria-label="Разделы"><NavLink to="/" end>Запуск</NavLink>{EditorPage && <NavLink to="/editor">Редактор</NavLink>}<NavLink to="/tasks">Задачи</NavLink></nav><label className="user-picker">Демопользователь<select value={userId} onChange={e => setUserId(e.target.value as DemoUserId)}>{(Object.keys(USERS) as DemoUserId[]).map(id => <option key={id} value={id}>{USERS[id]} ({id})</option>)}</select></label></header>
    <main className="app-main"><Routes key={userId}><Route path="/" element={<StartPage/>}/><Route path="/tasks" element={<TasksPage/>}/><Route path="/instances/:id" element={<InstancePage/>}/><Route path="/editor" element={EditorPage ? (userId === 'supervisor' ? <EditorPage/> : <p>Для работы в редакторе выберите руководителя.</p>) : <p>Редактор ещё не подключён.</p>}/><Route path="*" element={<p>Страница не найдена. <Link to="/">На главную</Link></p>}/></Routes></main></>
}
const root = document.getElementById('root')
if (!root) throw new Error('Не найден контейнер приложения.')
createRoot(root).render(<BrowserRouter><UserProvider><App/></UserProvider></BrowserRouter>)
